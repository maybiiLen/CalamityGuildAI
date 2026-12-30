using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.ModLoader;
using Terraria.UI.Chat;

namespace CalamityGuildAI18
{
    public class GuildPathVisualizer : ModSystem
    {
        public const int MaxVisSlots = 16;
        public const int MaxMicroSteps = 128;
        public const int MaxMacroPortals = 256;
        public const int MaxMpcPoints = 128;

        public static bool Enabled { get; set; } = false;

        private static readonly Rectangle UnitRect = new Rectangle(0, 0, 1, 1);
        private static readonly Vector2[] RingDirs = BuildRingDirections(8);
        private static readonly PathSnapshotSlot[] Slots = CreateSlotPool();
        private static int activeSlotCount;

        private sealed class PathSnapshotSlot
        {
            public bool Active;
            public int SlotIndex;
            public string MemberName = "";
            public NavStatus Status;
            public int StuckTier;
            public bool EscapeAsyncActive;
            public int TargetX;
            public int TargetY;

            public readonly MicroStep[] MicroPath = new MicroStep[MaxMicroSteps];
            public int MicroCursor;
            public int MicroLen;

            public readonly ushort[] MacroPortalX = new ushort[MaxMacroPortals];
            public readonly ushort[] MacroPortalY = new ushort[MaxMacroPortals];
            public int MacroCursor;
            public int MacroLen;

            public readonly Vector2[] MpcTrail = new Vector2[MaxMpcPoints];
            public int MpcLen;

            // Cached status label to avoid per-frame string allocations when state is unchanged
            public string CachedLabel = "";
            public string CachedName = "";
            public NavStatus CachedStatus = (NavStatus)255;
            public MicroAction CachedAction = (MicroAction)255;
            public int CachedStuckTier = -1;
            public bool CachedEscapeAsync;
            public bool CachedHasAction;
        }

        private static PathSnapshotSlot[] CreateSlotPool()
        {
            PathSnapshotSlot[] arr = new PathSnapshotSlot[MaxVisSlots];
            for (int i = 0; i < MaxVisSlots; i++)
                arr[i] = new PathSnapshotSlot();
            return arr;
        }

        private static Vector2[] BuildRingDirections(int segments)
        {
            Vector2[] dirs = new Vector2[segments];
            float step = MathHelper.TwoPi / segments;
            for (int i = 0; i < segments; i++)
            {
                float a = i * step;
                dirs[i] = new Vector2((float)Math.Cos(a), (float)Math.Sin(a));
            }
            return dirs;
        }

        public static bool Toggle()
        {
            Enabled = !Enabled;
            if (!Enabled)
                ClearFrameSnapshots();

            if (!Main.dedServ)
            {
                Main.NewText(
                    "[Nav Vis] Live Dijkstra & MPC path overlay " + (Enabled ? "ON" : "OFF"),
                    Enabled ? new Color(100, 235, 255) : new Color(175, 185, 200));
            }

            return Enabled;
        }

        public static void ClearFrameSnapshots()
        {
            for (int i = 0; i < activeSlotCount; i++)
                Slots[i].Active = false;
            activeSlotCount = 0;
        }

        public static void SubmitPathSnapshot(
            int slotIndex,
            string memberName,
            NavStatus status,
            int stuckTier,
            bool escapeAsyncActive,
            int targetX,
            int targetY,
            MicroStep[] microPath,
            int microCursor,
            int microLen,
            ushort[] macroPortalX,
            ushort[] macroPortalY,
            int macroCursor,
            int macroLen,
            Vector2[] mpcTrail,
            int mpcLen)
        {
            if (!Enabled)
                return;

            PathSnapshotSlot dst = null;
            for (int i = 0; i < activeSlotCount; i++)
            {
                if (Slots[i].Active && Slots[i].SlotIndex == slotIndex)
                {
                    dst = Slots[i];
                    break;
                }
            }

            if (dst == null)
            {
                if (activeSlotCount >= MaxVisSlots)
                    return;
                dst = Slots[activeSlotCount++];
            }

            dst.SlotIndex = slotIndex;
            dst.MemberName = memberName ?? "";
            dst.Status = status;
            dst.StuckTier = stuckTier;
            dst.EscapeAsyncActive = escapeAsyncActive;
            dst.TargetX = targetX;
            dst.TargetY = targetY;

            int copyMicro = 0;
            if (microPath != null && microLen > 0)
            {
                int srcLen = Math.Min(microLen, microPath.Length);
                copyMicro = Math.Min(srcLen, MaxMicroSteps);
                if (copyMicro > 0)
                    Array.Copy(microPath, 0, dst.MicroPath, 0, copyMicro);
            }
            dst.MicroLen = copyMicro;
            dst.MicroCursor = copyMicro > 0 ? Math.Clamp(microCursor, 0, copyMicro) : 0;

            int copyMacro = 0;
            if (macroPortalX != null && macroPortalY != null && macroLen > 0)
            {
                int srcLen = Math.Min(macroLen, Math.Min(macroPortalX.Length, macroPortalY.Length));
                copyMacro = Math.Min(srcLen, MaxMacroPortals);
                if (copyMacro > 0)
                {
                    Array.Copy(macroPortalX, 0, dst.MacroPortalX, 0, copyMacro);
                    Array.Copy(macroPortalY, 0, dst.MacroPortalY, 0, copyMacro);
                }
            }
            dst.MacroLen = copyMacro;
            dst.MacroCursor = copyMacro > 0 ? Math.Clamp(macroCursor, 0, copyMacro) : 0;

            int copyMpc = 0;
            if (mpcTrail != null && mpcLen > 0)
            {
                int srcLen = Math.Min(mpcLen, mpcTrail.Length);
                copyMpc = Math.Min(srcLen, MaxMpcPoints);
                if (copyMpc > 0)
                    Array.Copy(mpcTrail, 0, dst.MpcTrail, 0, copyMpc);
            }
            dst.MpcLen = copyMpc;

            dst.Active = true;
        }

        public override void OnWorldLoad()
        {
            ClearFrameSnapshots();
        }

        public override void OnWorldUnload()
        {
            ClearFrameSnapshots();
        }

        public override void Unload()
        {
            Enabled = false;
            ClearFrameSnapshots();
        }

        public override void PostDrawTiles()
        {
            if (!Enabled || Main.gameMenu || Main.dedServ)
                return;

            if (Main.mapFullscreen || Main.netMode != 0 || activeSlotCount <= 0)
                return;

            Texture2D px = TextureAssets.MagicPixel != null ? TextureAssets.MagicPixel.Value : null;
            if (px == null)
                return;

            bool spectating = BossSpectateSystem.IsSpectating;
            int watchedSlot = spectating ? BossSpectateSystem.WatchedSlot : -1;

            bool began = false;
            try
            {
                SpriteBatch sb = Main.spriteBatch;

                for (int i = 0; i < activeSlotCount; i++)
                {
                    PathSnapshotSlot slot = Slots[i];
                    if (slot == null || !slot.Active)
                        continue;

                    if (slot.Status == NavStatus.Idle &&
                        slot.MicroLen == 0 &&
                        slot.MacroLen == 0 &&
                        slot.MpcLen == 0 &&
                        !slot.EscapeAsyncActive)
                    {
                        continue;
                    }

                    Player body = (slot.SlotIndex >= 0 && slot.SlotIndex < Main.maxPlayers) ? Main.player[slot.SlotIndex] : null;
                    bool hasBody = body != null && body.active && !body.dead;

                    if (!IsSlotPotentiallyVisible(slot, body, hasBody))
                        continue;

                    if (!began)
                    {
                        sb.Begin(
                            SpriteSortMode.Deferred,
                            BlendState.AlphaBlend,
                            SamplerState.LinearClamp,
                            DepthStencilState.None,
                            Main.Rasterizer,
                            null,
                            Main.GameViewMatrix.TransformationMatrix);
                        began = true;
                    }

                    bool isWatched = spectating && slot.SlotIndex == watchedSlot;
                    float alphaScale = spectating ? (isWatched ? 1.0f : 0.45f) : 0.90f;

                    DrawMacroAndTarget(sb, px, slot, isWatched, alphaScale);
                    DrawMicroPath(sb, px, slot, body, hasBody, isWatched, alphaScale);
                    DrawMpcTrail(sb, px, slot, isWatched, alphaScale);

                    if (hasBody)
                        DrawCompanionLabel(sb, px, slot, body, isWatched, alphaScale);
                }
            }
            catch { }
            finally
            {
                if (began)
                {
                    try
                    {
                        Main.spriteBatch.End();
                    }
                    catch { }
                }
            }
        }

        private static bool IsSlotPotentiallyVisible(PathSnapshotSlot s, Player body, bool hasBody)
        {
            const float margin = 520f;
            float minX = Main.screenPosition.X - margin;
            float maxX = Main.screenPosition.X + Main.screenWidth + margin;
            float minY = Main.screenPosition.Y - margin;
            float maxY = Main.screenPosition.Y + Main.screenHeight + margin;

            if (hasBody)
            {
                Vector2 c = body.Center;
                if (c.X >= minX && c.X <= maxX && c.Y >= minY && c.Y <= maxY)
                    return true;
            }

            if (s.TargetX > 0 && s.TargetY > 0)
            {
                float tx = s.TargetX * 16f + 8f;
                float ty = s.TargetY * 16f + 8f;
                if (tx >= minX && tx <= maxX && ty >= minY && ty <= maxY)
                    return true;
            }

            int microStart = Math.Max(0, s.MicroCursor);
            for (int i = microStart; i < s.MicroLen; i += 2)
            {
                float wx = (s.MicroPath[i].TargetX + 1f) * 16f;
                float wy = (s.MicroPath[i].TargetY + 0.5f) * 16f;
                if (wx >= minX && wx <= maxX && wy >= minY && wy <= maxY)
                    return true;
            }

            int macroStart = Math.Max(0, s.MacroCursor);
            for (int i = macroStart; i < s.MacroLen; i++)
            {
                ushort px = s.MacroPortalX[i];
                ushort py = s.MacroPortalY[i];
                if (px == 0 && py == 0)
                    continue;
                float wx = px * 16f + 8f;
                float wy = py * 16f + 8f;
                if (wx >= minX && wx <= maxX && wy >= minY && wy <= maxY)
                    return true;
            }

            for (int i = 0; i < s.MpcLen; i += 2)
            {
                Vector2 pt = s.MpcTrail[i];
                if (pt.X >= minX && pt.X <= maxX && pt.Y >= minY && pt.Y <= maxY)
                    return true;
            }

            return false;
        }

        private static void DrawMacroAndTarget(SpriteBatch sb, Texture2D px, PathSnapshotSlot s, bool isWatched, float alphaScale)
        {
            Color violet = new Color(205, 115, 255);
            Color nextViolet = new Color(235, 165, 255);

            int start = Math.Max(0, s.MacroCursor);
            bool hasPrev = false;
            Vector2 prevWorld = Vector2.Zero;

            for (int i = start; i < s.MacroLen; i++)
            {
                ushort mx = s.MacroPortalX[i];
                ushort my = s.MacroPortalY[i];
                if (mx == 0 && my == 0)
                    continue;

                Vector2 portalWorld = new Vector2(mx * 16f + 8f, my * 16f + 8f);

                if (hasPrev)
                {
                    float distSq = Vector2.DistanceSquared(prevWorld, portalWorld);
                    if (distSq > 4f && distSq <= 2400f * 2400f)
                        DrawLine(sb, px, prevWorld, portalWorld, violet * (0.38f * alphaScale), isWatched ? 2.0f : 1.5f);
                }

                bool isNext = i == start;
                float size = isNext ? (isWatched ? 13f : 11f) : (isWatched ? 9f : 8f);
                DrawDiamond(sb, px, portalWorld, size + 2f, new Color(24, 12, 36) * (0.75f * alphaScale));
                DrawDiamond(sb, px, portalWorld, size, (isNext ? nextViolet : violet) * (0.90f * alphaScale));
                if (isNext)
                    DrawDiamond(sb, px, portalWorld, 4.5f, Color.White * (0.92f * alphaScale));

                prevWorld = portalWorld;
                hasPrev = true;
            }

            if (s.TargetX > 0 && s.TargetY > 0)
            {
                Color targetCol = isWatched ? Color.Gold : violet;
                DrawTargetBeacon(sb, px, s.TargetX, s.TargetY, targetCol, alphaScale);
            }
        }

        private static void DrawMicroPath(SpriteBatch sb, Texture2D px, PathSnapshotSlot s, Player body, bool hasBody, bool isWatched, float alphaScale)
        {
            if (s.MicroLen <= 0)
                return;

            int cur = Math.Clamp(s.MicroCursor, 0, s.MicroLen);

            // Subtle breadcrumbs for recently completed steps
            int crumbStart = Math.Max(0, cur - 6);
            for (int i = crumbStart; i < cur; i++)
            {
                MicroStep past = s.MicroPath[i];
                Vector2 pastPos = new Vector2((past.TargetX + 1f) * 16f, (past.TargetY + 0.5f) * 16f);
                DrawDot(sb, px, pastPos, 3f, Color.Gray * (0.28f * alphaScale));
            }

            if (cur >= s.MicroLen)
                return;

            bool hasPrev = hasBody;
            Vector2 prevWorld = hasBody ? new Vector2(body.Center.X, body.Bottom.Y - 8f) : Vector2.Zero;
            int remaining = s.MicroLen - cur;
            float baseThickness = isWatched ? 2.6f : 2.0f;

            for (int i = cur; i < s.MicroLen; i++)
            {
                MicroStep step = s.MicroPath[i];
                Vector2 stepWorld = new Vector2((step.TargetX + 1f) * 16f, (step.TargetY + 0.5f) * 16f);
                Color actionCol = GetActionColor(step.Action);

                bool isCurrent = i == cur;
                float t = remaining > 1 ? (float)(i - cur) / (remaining - 1) : 0f;
                float stepAlpha = alphaScale * (isCurrent ? 1.0f : MathHelper.Lerp(0.92f, 0.58f, t));

                // Connecting segment
                if (hasPrev)
                {
                    float distSq = Vector2.DistanceSquared(prevWorld, stepWorld);
                    if (distSq > 4f && distSq <= 1200f * 1200f)
                    {
                        float lineWidth = isCurrent ? baseThickness + 0.6f : baseThickness;
                        DrawLine(sb, px, prevWorld, stepWorld, actionCol * (stepAlpha * 0.85f), lineWidth);
                    }
                }

                // Action-specific world geometry overlays
                if (step.Action == MicroAction.Grapple)
                {
                    int ax = step.AuxX > 0 ? step.AuxX : step.TargetX;
                    int ay = step.AuxY > 0 ? step.AuxY : Math.Max(46, step.TargetY - 2);
                    Vector2 anchorWorld = new Vector2(ax * 16f + 8f, ay * 16f + 8f);
                    Vector2 ropeFrom = (isCurrent && hasBody) ? body.Center : (hasPrev ? prevWorld : stepWorld);

                    DrawLine(sb, px, ropeFrom, anchorWorld, Color.Magenta * (stepAlpha * 0.95f), isCurrent ? 2.4f : 1.8f);
                    DrawLine(sb, px, anchorWorld, stepWorld, Color.Magenta * (stepAlpha * 0.45f), 1.4f);
                    DrawHollowTileBox(sb, px, ax, ay, 1, 1, Color.Magenta * stepAlpha, Color.Magenta * (stepAlpha * 0.22f), isCurrent ? 2 : 1);
                    DrawDot(sb, px, anchorWorld, 5f, Color.White * stepAlpha);
                }
                else if (IsDigAction(step.Action))
                {
                    int footTopY = Math.Max(1, step.TargetY - 2);
                    DrawHollowTileBox(
                        sb,
                        px,
                        step.TargetX,
                        footTopY,
                        2,
                        3,
                        Color.OrangeRed * (stepAlpha * 0.90f),
                        Color.OrangeRed * (stepAlpha * 0.12f),
                        isCurrent ? 2 : 1);

                    if (step.AuxX > 0 && step.AuxY > 0)
                    {
                        DrawHollowTileBox(
                            sb,
                            px,
                            step.AuxX,
                            step.AuxY,
                            1,
                            1,
                            Color.OrangeRed * stepAlpha,
                            Color.OrangeRed * (stepAlpha * 0.24f),
                            2);
                    }
                }
                else if (step.Action == MicroAction.PlacePlatform ||
                         step.Action == MicroAction.PlaceRope ||
                         step.Action == MicroAction.PlaceBlock)
                {
                    int pxTile = step.AuxX > 0 ? step.AuxX : step.TargetX;
                    int pyTile = step.AuxY > 0 ? step.AuxY : (step.TargetY + 1);
                    DrawHollowTileBox(
                        sb,
                        px,
                        pxTile,
                        pyTile,
                        1,
                        1,
                        Color.DeepSkyBlue * (stepAlpha * 0.95f),
                        Color.DeepSkyBlue * (stepAlpha * 0.20f),
                        isCurrent ? 2 : 1);
                }

                // Waypoint node marker
                if (isCurrent)
                {
                    DrawDot(sb, px, stepWorld, 8f, new Color(12, 16, 22) * (0.75f * alphaScale));
                    DrawDot(sb, px, stepWorld, 6f, actionCol * stepAlpha);
                    DrawDot(sb, px, stepWorld, 2f, Color.White * stepAlpha);
                }
                else
                {
                    DrawDot(sb, px, stepWorld, 4f, actionCol * stepAlpha);
                }

                prevWorld = stepWorld;
                hasPrev = true;
            }
        }

        private static void DrawMpcTrail(SpriteBatch sb, Texture2D px, PathSnapshotSlot s, bool isWatched, float alphaScale)
        {
            int len = s.MpcLen;
            if (len <= 0)
                return;

            bool hasPrev = false;
            Vector2 prev = Vector2.Zero;
            Vector2 lastValid = Vector2.Zero;
            bool hasLastValid = false;

            for (int i = 0; i < len; i++)
            {
                Vector2 pt = s.MpcTrail[i];
                if ((pt.X == 0f && pt.Y == 0f) || float.IsNaN(pt.X) || float.IsNaN(pt.Y))
                    continue;

                float t = len > 1 ? (float)i / (len - 1) : 0f;
                Color c = Color.Lerp(Color.Cyan, Color.Gold, t);

                if (hasPrev)
                {
                    float distSq = Vector2.DistanceSquared(prev, pt);
                    if (distSq > 1f && distSq <= 96f * 96f)
                        DrawLine(sb, px, prev, pt, c * (0.72f * alphaScale), isWatched ? 2.0f : 1.5f);
                }

                float dotSize = isWatched ? 4f : 3f;
                DrawDot(sb, px, pt, dotSize, c * (0.95f * alphaScale));

                prev = pt;
                hasPrev = true;
                lastValid = pt;
                hasLastValid = true;
            }

            if (hasLastValid)
            {
                DrawDiamond(sb, px, lastValid, isWatched ? 7.5f : 6f, Color.Gold * (0.95f * alphaScale));
                DrawDiamond(sb, px, lastValid, 3f, Color.White * (0.95f * alphaScale));
            }
        }

        private static void DrawCompanionLabel(
            SpriteBatch sb,
            Texture2D px,
            PathSnapshotSlot s,
            Player body,
            bool isWatched,
            float alphaScale)
        {
            var fontAsset = FontAssets.MouseText;
            var font = (fontAsset != null && fontAsset.IsLoaded) ? fontAsset.Value : null;
            if (font == null)
                return;

            Vector2 anchorScreen = new Vector2(body.Center.X, body.Top.Y - 22f) - Main.screenPosition;
            if (anchorScreen.X < -240f || anchorScreen.X > Main.screenWidth + 240f ||
                anchorScreen.Y < -80f || anchorScreen.Y > Main.screenHeight + 80f)
            {
                return;
            }

            bool hasAction = s.MicroLen > 0 && s.MicroCursor >= 0 && s.MicroCursor < s.MicroLen;
            MicroAction curAct = hasAction ? s.MicroPath[s.MicroCursor].Action : MicroAction.Walk;
            string label = GetCachedLabel(s, hasAction, curAct);
            if (string.IsNullOrEmpty(label))
                return;

            const float scale = 0.68f;
            Vector2 textSize = font.MeasureString(label) * scale;
            Vector2 textPos = new Vector2(anchorScreen.X - textSize.X * 0.5f, anchorScreen.Y - textSize.Y);

            // Subtle dark pill backdrop for crisp legibility in any biome
            Rectangle bgRect = new Rectangle(
                (int)(textPos.X - 4f),
                (int)(textPos.Y - 2f),
                (int)(textSize.X + 8f),
                (int)(textSize.Y + 3f));
            sb.Draw(px, bgRect, UnitRect, new Color(14, 18, 26) * (0.72f * alphaScale));

            Color textCol;
            if (s.EscapeAsyncActive)
                textCol = new Color(255, 165, 70);
            else if (s.Status == NavStatus.StuckRecovering || s.Status == NavStatus.Unreachable)
                textCol = Color.OrangeRed;
            else if (s.Status == NavStatus.YieldedToCombat)
                textCol = Color.LightSalmon;
            else if (s.Status == NavStatus.Arrived)
                textCol = Color.LightGreen;
            else if (isWatched)
                textCol = Color.Gold;
            else if (hasAction)
                textCol = Color.Lerp(GetActionColor(curAct), Color.White, 0.35f);
            else
                textCol = new Color(210, 235, 255);

            ChatManager.DrawColorCodedStringWithShadow(
                sb,
                font,
                label,
                textPos,
                textCol * alphaScale,
                0f,
                Vector2.Zero,
                new Vector2(scale));
        }

        private static string GetCachedLabel(PathSnapshotSlot s, bool hasAction, MicroAction curAct)
        {
            if (s.CachedStatus == s.Status &&
                s.CachedHasAction == hasAction &&
                s.CachedAction == curAct &&
                s.CachedStuckTier == s.StuckTier &&
                s.CachedEscapeAsync == s.EscapeAsyncActive &&
                string.Equals(s.CachedName, s.MemberName, StringComparison.Ordinal))
            {
                return s.CachedLabel;
            }

            string prefix = !string.IsNullOrEmpty(s.MemberName) ? (s.MemberName + ": ") : "";
            string actText = hasAction ? curAct.ToString() : "-";
            string tierText = s.EscapeAsyncActive
                ? (s.StuckTier > 0 ? ("T" + s.StuckTier + " [ESC]") : "[ESC]")
                : ("T" + s.StuckTier);

            s.CachedName = s.MemberName;
            s.CachedStatus = s.Status;
            s.CachedHasAction = hasAction;
            s.CachedAction = curAct;
            s.CachedStuckTier = s.StuckTier;
            s.CachedEscapeAsync = s.EscapeAsyncActive;
            s.CachedLabel = prefix + s.Status + " | " + actText + " | " + tierText;
            return s.CachedLabel;
        }

        private static bool IsDigAction(MicroAction action)
        {
            return action == MicroAction.DigWalk ||
                   action == MicroAction.DigDiagUp ||
                   action == MicroAction.DigDiagDown ||
                   action == MicroAction.DigShaftDown ||
                   action == MicroAction.DigShaftUp;
        }

        private static Color GetActionColor(MicroAction action)
        {
            switch (action)
            {
                case MicroAction.Walk:
                case MicroAction.StepUp:
                    return Color.LimeGreen;
                case MicroAction.Jump:
                case MicroAction.DoubleJump:
                    return Color.Cyan;
                case MicroAction.WingFly:
                    return Color.Gold;
                case MicroAction.Grapple:
                    return Color.Magenta;
                case MicroAction.DigWalk:
                case MicroAction.DigDiagUp:
                case MicroAction.DigDiagDown:
                case MicroAction.DigShaftDown:
                case MicroAction.DigShaftUp:
                    return Color.OrangeRed;
                case MicroAction.PlacePlatform:
                case MicroAction.PlaceRope:
                case MicroAction.PlaceBlock:
                    return Color.DeepSkyBlue;
                case MicroAction.Drop:
                    return Color.SkyBlue;
                case MicroAction.Swim:
                    return Color.CornflowerBlue;
                case MicroAction.ClimbRope:
                    return new Color(225, 195, 120);
                case MicroAction.OpenDoor:
                    return Color.YellowGreen;
                case MicroAction.TeleportPylon:
                case MicroAction.TeleportItem:
                    return Color.Violet;
                default:
                    return Color.White;
            }
        }

        private static void DrawTargetBeacon(SpriteBatch sb, Texture2D px, int targetX, int targetY, Color color, float alphaScale)
        {
            Vector2 center = new Vector2(targetX * 16f + 8f, targetY * 16f + 8f);
            float sx = center.X - Main.screenPosition.X;
            float sy = center.Y - Main.screenPosition.Y;
            if (sx < -64f || sx > Main.screenWidth + 64f || sy < -64f || sy > Main.screenHeight + 64f)
                return;

            float pulse = 0.5f + 0.5f * (float)Math.Sin(Main.GameUpdateCount * 0.12f);
            float radius = 14f + 3f * pulse;

            // Tile box around target tile
            DrawHollowTileBox(sb, px, targetX, targetY, 1, 1, color * (0.70f * alphaScale), color * (0.14f * alphaScale), 1);

            // Pulsing beacon ring (8-segment polygon)
            Color ringCol = color * ((0.78f + 0.20f * pulse) * alphaScale);
            for (int i = 0; i < RingDirs.Length; i++)
            {
                Vector2 a = center + RingDirs[i] * radius;
                Vector2 b = center + RingDirs[(i + 1) % RingDirs.Length] * radius;
                DrawLine(sb, px, a, b, ringCol, 2.0f);
            }

            // Center diamond marker
            DrawDiamond(sb, px, center, 6f, color * (0.95f * alphaScale));
            DrawDiamond(sb, px, center, 2.5f, Color.White * (0.95f * alphaScale));
        }

        private static void DrawLine(SpriteBatch sb, Texture2D px, Vector2 worldA, Vector2 worldB, Color color, float thickness)
        {
            Vector2 a = worldA - Main.screenPosition;
            Vector2 b = worldB - Main.screenPosition;

            float minX = a.X < b.X ? a.X : b.X;
            float maxX = a.X > b.X ? a.X : b.X;
            float minY = a.Y < b.Y ? a.Y : b.Y;
            float maxY = a.Y > b.Y ? a.Y : b.Y;
            if (maxX < -64f || minX > Main.screenWidth + 64f || maxY < -64f || minY > Main.screenHeight + 64f)
                return;

            Vector2 delta = b - a;
            float distSq = delta.LengthSquared();
            if (distSq < 0.25f)
                return;

            float dist = (float)Math.Sqrt(distSq);
            float angle = (float)Math.Atan2(delta.Y, delta.X);
            sb.Draw(px, a, UnitRect, color, angle, new Vector2(0f, 0.5f), new Vector2(dist, thickness), SpriteEffects.None, 0f);
        }

        private static void DrawDot(SpriteBatch sb, Texture2D px, Vector2 worldPos, float size, Color color)
        {
            float sx = worldPos.X - Main.screenPosition.X;
            float sy = worldPos.Y - Main.screenPosition.Y;
            if (sx < -size - 4f || sx > Main.screenWidth + size + 4f || sy < -size - 4f || sy > Main.screenHeight + size + 4f)
                return;

            int sz = Math.Max(1, (int)Math.Round(size));
            float half = sz * 0.5f;
            sb.Draw(px, new Rectangle((int)(sx - half), (int)(sy - half), sz, sz), UnitRect, color);
        }

        private static void DrawDiamond(SpriteBatch sb, Texture2D px, Vector2 worldPos, float size, Color color)
        {
            float sx = worldPos.X - Main.screenPosition.X;
            float sy = worldPos.Y - Main.screenPosition.Y;
            if (sx < -size - 8f || sx > Main.screenWidth + size + 8f || sy < -size - 8f || sy > Main.screenHeight + size + 8f)
                return;

            sb.Draw(px, new Vector2(sx, sy), UnitRect, color, MathHelper.PiOver4, new Vector2(0.5f, 0.5f), new Vector2(size, size), SpriteEffects.None, 0f);
        }

        private static void DrawHollowTileBox(SpriteBatch sb, Texture2D px, int tileX, int tileY, int tilesW, int tilesH, Color borderColor, Color fillColor, int borderPx)
        {
            float sx = tileX * 16f - Main.screenPosition.X;
            float sy = tileY * 16f - Main.screenPosition.Y;
            int w = tilesW * 16;
            int h = tilesH * 16;
            if (sx < -w - 8f || sx > Main.screenWidth + 8f || sy < -h - 8f || sy > Main.screenHeight + 8f)
                return;

            int ix = (int)sx;
            int iy = (int)sy;
            int t = Math.Max(1, borderPx);

            if (fillColor.A > 0)
                sb.Draw(px, new Rectangle(ix, iy, w, h), UnitRect, fillColor);

            sb.Draw(px, new Rectangle(ix, iy, w, t), UnitRect, borderColor);
            sb.Draw(px, new Rectangle(ix, iy + h - t, w, t), UnitRect, borderColor);
            sb.Draw(px, new Rectangle(ix, iy, t, h), UnitRect, borderColor);
            sb.Draw(px, new Rectangle(ix + w - t, iy, t, h), UnitRect, borderColor);
        }
    }
}
