using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI16
{
    public class GuildWormholeSystem : ModSystem
    {
        private static readonly Color WormholeColor = new Color(130, 215, 255);
        private static readonly Color WormholeWarnColor = new Color(255, 175, 115);

        public static bool WormholeToPlayer(Player traveler, Player target, string reason, bool announce = true)
        {
            if (Main.dedServ || Main.netMode != 0)
                return false;
            if (traveler == null || !traveler.active || traveler.dead)
                return false;
            if (target == null || !target.active || target.dead)
                return false;
            if (traveler.whoAmI == target.whoAmI)
                return false;

            Vector2 dest = FindSafeArrivalNearPlayer(traveler, target, 0);
            return ExecuteWormhole(traveler, target, dest, reason, announce);
        }

        public static int WormholeSquadToPlayer(Player owner, Player anchor, string reason)
        {
            if (Main.dedServ || Main.netMode != 0)
                return 0;
            if (owner == null || !owner.active)
                return 0;
            if (anchor == null || !anchor.active || anchor.dead)
                anchor = owner;
            if (anchor == null || !anchor.active || anchor.dead)
                return 0;

            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(owner);
            int warped = 0;

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || m.Body == null || !m.Body.active || m.Body.dead)
                    continue;
                if (m.Body.whoAmI == anchor.whoAmI)
                    continue;

                Vector2 dest = FindSafeArrivalNearPlayer(m.Body, anchor, warped + 1);
                if (ExecuteWormhole(m.Body, anchor, dest, reason, false))
                {
                    GuildPathScheduler.ClearTarget(m.SlotIndex);
                    warped++;
                }
            }

            if (warped > 0 && ShouldAnnounce())
            {
                string anchorName = !string.IsNullOrWhiteSpace(anchor.name) ? anchor.name : "Anchor";
                string why = !string.IsNullOrWhiteSpace(reason) ? reason : "Rally";
                Main.NewText("[Wormhole] Squad wormholed to " + anchorName + " for " + why + "!", WormholeColor);
            }

            return warped;
        }

        public static bool TryWormholeKiritoToMember(Player kirito, string query)
        {
            if (Main.dedServ || Main.netMode != 0)
                return false;
            if (kirito == null || !kirito.active || kirito.dead)
                return false;

            List<GuildMember> members = CompanionBridge.GetAllActiveMembers(kirito);
            if (members.Count == 0)
            {
                Main.NewText("[Wormhole] No active guild companions to wormhole to.", WormholeWarnColor);
                return false;
            }

            string q = query != null ? query.Trim() : "";
            if (q.Length == 0)
            {
                Main.NewText("[Wormhole] Specify a companion name (e.g. Asuna, Eugeo, Alice).", WormholeWarnColor);
                return false;
            }

            // Support raw slot number or 1-based roster index
            if (int.TryParse(q, out int num))
            {
                if (num >= 1 && num <= members.Count)
                    return TryWormholeKiritoToSlot(kirito, members[num - 1].SlotIndex);
                if (num >= 0 && num < Main.maxPlayers && num != kirito.whoAmI)
                    return TryWormholeKiritoToSlot(kirito, num);
            }

            GuildMember exact = null;
            GuildMember prefix = null;
            GuildMember contains = null;

            for (int i = 0; i < members.Count; i++)
            {
                GuildMember m = members[i];
                if (m == null || string.IsNullOrWhiteSpace(m.Name))
                    continue;
                if (string.Equals(m.Name, q, StringComparison.OrdinalIgnoreCase))
                {
                    exact = m;
                    break;
                }
                if (prefix == null && m.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase))
                    prefix = m;
                if (contains == null && m.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    contains = m;
            }

            GuildMember chosen = exact ?? prefix ?? contains;
            if (chosen == null || chosen.Body == null || !chosen.Body.active)
            {
                Main.NewText("[Wormhole] Could not find active companion '" + q + "'.", WormholeWarnColor);
                return false;
            }

            if (chosen.Body.dead)
            {
                Main.NewText("[Wormhole] " + chosen.Name + " is currently KO'd and recovering.", WormholeWarnColor);
                return false;
            }

            return TryWormholeKiritoToSlot(kirito, chosen.SlotIndex);
        }

        public static bool TryWormholeKiritoToSlot(Player kirito, int slotIndex)
        {
            if (Main.dedServ || Main.netMode != 0)
                return false;
            if (kirito == null || !kirito.active || kirito.dead)
                return false;
            if (slotIndex < 0 || slotIndex >= Main.maxPlayers || slotIndex == kirito.whoAmI)
                return false;

            Player target = Main.player[slotIndex];
            if (target == null || !target.active || target.dead)
                return false;

            string goal = SlowBrainDirector.Instance != null
                ? SlowBrainDirector.Instance.GetGoalDisplayName("", target.name)
                : "";
            string reason = !string.IsNullOrWhiteSpace(goal) ? goal : "Link";

            return WormholeToPlayer(kirito, target, reason, true);
        }

        public static Vector2 FindSafeTileTeleportPos(int tileX, int tileY, int entityHeight = 42)
        {
            int cx = Math.Clamp(tileX, 48, Main.maxTilesX - 48);
            int cy = Math.Clamp(tileY, 48, Main.maxTilesY - 48);

            if (IsSafeArrivalFootprint(cx, cy))
                return new Vector2(cx * 16f + 6f, (cy + 1) * 16f - entityHeight);

            // Spiral scan up to +/- 14 tiles for a safe 2x3 non-solid, non-lava arrival pocket
            for (int r = 1; r <= 14; r++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    int x = cx + dx;
                    if (IsSafeArrivalFootprint(x, cy - r))
                        return new Vector2(x * 16f + 6f, (cy - r + 1) * 16f - entityHeight);
                    if (IsSafeArrivalFootprint(x, cy + r))
                        return new Vector2(x * 16f + 6f, (cy + r + 1) * 16f - entityHeight);
                }
                for (int dy = -r + 1; dy <= r - 1; dy++)
                {
                    int y = cy + dy;
                    if (IsSafeArrivalFootprint(cx - r, y))
                        return new Vector2((cx - r) * 16f + 6f, (y + 1) * 16f - entityHeight);
                    if (IsSafeArrivalFootprint(cx + r, y))
                        return new Vector2((cx + r) * 16f + 6f, (y + 1) * 16f - entityHeight);
                }
            }

            int sy = WorldBiomeLocator.FindSurfaceY(cx);
            return new Vector2(cx * 16f + 6f, sy * 16f);
        }

        private static bool ExecuteWormhole(Player traveler, Player target, Vector2 dest, string reason, bool announce)
        {
            dest.X = MathHelper.Clamp(dest.X, 46f * 16f, (Main.maxTilesX - 46) * 16f);
            dest.Y = MathHelper.Clamp(dest.Y, 46f * 16f, (Main.maxTilesY - 46) * 16f);

            // Dismount if destination headroom is tight (< 5 tiles clear)
            if (traveler.mount != null && traveler.mount.Active && !HasMountHeadroom(dest, traveler))
                traveler.mount.Dismount(traveler);

            // Release any active grappling hooks before warping
            traveler.RemoveAllGrapplingHooks();

            // Departure cyan/purple swirl
            SpawnWormholeSwirl(traveler.position, traveler.width, traveler.height);

            if (traveler.whoAmI == Main.myPlayer)
                Main.mapFullscreen = false;

            // Authentic Recall/Wormhole teleport style
            traveler.Teleport(dest, TeleportationStyleID.RecallPotion, 0);
            traveler.velocity = Vector2.Zero;
            traveler.fallStart = (int)(traveler.position.Y / 16f);
            traveler.fallStart2 = traveler.fallStart;
            traveler.gfxOffY = 0f;

            // Arrival cyan/purple swirl + sound
            SpawnWormholeSwirl(traveler.position, traveler.width, traveler.height);
            SoundEngine.PlaySound(SoundID.Item6, traveler.Center);

            if (announce && ShouldAnnounce())
            {
                string fromName = !string.IsNullOrWhiteSpace(traveler.name) ? traveler.name : "Player";
                string toName = !string.IsNullOrWhiteSpace(target.name) ? target.name : "Companion";
                string suffix = !string.IsNullOrWhiteSpace(reason) ? (" (" + reason + ")") : "";
                Main.NewText("[Wormhole] " + fromName + " wormholed to " + toName + suffix + "!", WormholeColor);
            }

            return true;
        }

        private static Vector2 FindSafeArrivalNearPlayer(Player traveler, Player target, int spreadIndex)
        {
            int baseTx = Math.Clamp((int)(target.Center.X / 16f), 48, Main.maxTilesX - 48);
            int baseFootTy = Math.Clamp((int)((target.Bottom.Y - 2f) / 16f), 48, Main.maxTilesY - 48);
            int h = traveler != null && traveler.height > 0 ? traveler.height : 42;

            // Prefer slight horizontal spread within +/- 3 tiles so squadmates don't stack identically
            int[] dxOrder;
            if (spreadIndex == 0)
                dxOrder = new int[] { 0, 1, -1, 2, -2, 3, -3 };
            else if ((spreadIndex & 1) == 1)
                dxOrder = new int[] { 2, 1, 3, -1, -2, -3, 0 };
            else
                dxOrder = new int[] { -2, -1, -3, 1, 2, 3, 0 };

            int[] dyOrder = new int[] { 0, -1, 1, -2, 2, -3 };

            for (int yi = 0; yi < dyOrder.Length; yi++)
            {
                int ty = baseFootTy + dyOrder[yi];
                for (int xi = 0; xi < dxOrder.Length; xi++)
                {
                    int tx = baseTx + dxOrder[xi];
                    if (IsSafeArrivalFootprint(tx, ty))
                        return new Vector2(tx * 16f + 6f, (ty + 1) * 16f - h);
                }
            }

            return WorldBiomeLocator.FindSafeTeleportPos(target);
        }

        private static bool IsSafeArrivalFootprint(int footTx, int footTy)
        {
            if (footTx < 46 || footTx >= Main.maxTilesX - 47 || footTy < 48 || footTy >= Main.maxTilesY - 46)
                return false;

            for (int dx = 0; dx <= 1; dx++)
            {
                for (int dy = 0; dy <= 2; dy++)
                {
                    Tile t = Framing.GetTileSafely(footTx + dx, footTy - dy);
                    if (t.HasTile && !t.IsActuated && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                        return false;
                    if (t.LiquidAmount > 32 && (t.LiquidType == LiquidID.Lava || t.LiquidType == LiquidID.Shimmer))
                        return false;
                }
            }

            // Also avoid spawning directly over an open lava/shimmer pit 1 tile below feet
            for (int dx = 0; dx <= 1; dx++)
            {
                Tile below = Framing.GetTileSafely(footTx + dx, footTy + 1);
                if (below.LiquidAmount > 64 && (below.LiquidType == LiquidID.Lava || below.LiquidType == LiquidID.Shimmer))
                    return false;
            }

            return true;
        }

        private static bool HasMountHeadroom(Vector2 dest, Player traveler)
        {
            int tx = Math.Clamp((int)((dest.X + traveler.width * 0.5f) / 16f), 46, Main.maxTilesX - 47);
            int footTy = Math.Clamp((int)((dest.Y + traveler.height - 2f) / 16f), 50, Main.maxTilesY - 46);
            for (int dx = -1; dx <= 1; dx++)
            {
                for (int dy = 0; dy <= 4; dy++)
                {
                    Tile t = Framing.GetTileSafely(tx + dx, footTy - dy);
                    if (t.HasTile && !t.IsActuated && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                        return false;
                }
            }
            return true;
        }

        private static void SpawnWormholeSwirl(Vector2 pos, int width, int height)
        {
            Vector2 center = pos + new Vector2(width * 0.5f, height * 0.5f);
            for (int i = 0; i < 18; i++)
            {
                float angle = MathHelper.TwoPi * (i / 18f);
                Vector2 dir = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));

                Dust cyan = Dust.NewDustDirect(pos, width, height, DustID.MagicMirror, dir.X * 2.4f, dir.Y * 2.4f, 110, new Color(110, 235, 255), 1.35f);
                cyan.noGravity = true;

                if ((i & 1) == 0)
                {
                    Dust purple = Dust.NewDustDirect(center - new Vector2(6f, 6f), 12, 12, DustID.DungeonSpirit, -dir.X * 1.9f, -dir.Y * 1.9f, 90, new Color(195, 130, 255), 1.25f);
                    purple.noGravity = true;
                }
            }
        }

        private static bool ShouldAnnounce()
        {
            GuildAIConfig cfg = GuildAIConfig.Instance;
            return cfg == null || cfg.ShowGuildChatUpdates;
        }
    }
}
