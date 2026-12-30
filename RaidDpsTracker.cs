using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    public class RaidParseRow
    {
        public string Name;
        public string ClassTag;
        public long Damage;
        public float Percent;
        public int Dps;
    }

    public class RaidParseSummary
    {
        public string BossName = "";
        public bool Victory;
        public double DurationSeconds;
        public long TotalDamage;
        public List<RaidParseRow> Rows = new List<RaidParseRow>();
    }

    public class RaidDpsTracker : GlobalNPC
    {
        private static readonly Color HeaderVictoryColor = new Color(255, 225, 115);
        private static readonly Color HeaderWipeColor = new Color(255, 150, 120);
        private static readonly Color Rank1Color = new Color(255, 235, 120);
        private static readonly Color LeaderRowColor = new Color(135, 235, 255);
        private static readonly Color GuildRowColor = new Color(225, 235, 250);
        private static readonly Color DotRowColor = new Color(185, 175, 200);

        private static bool encounterActive;
        private static uint encounterStartTick;
        private static string currentBossName = "";
        private static readonly Dictionary<int, long> damageBySlot = new Dictionary<int, long>();
        private static readonly Dictionary<int, string> slotNameCache = new Dictionary<int, string>();
        private static readonly Dictionary<int, string> slotClassCache = new Dictionary<int, string>();
        private static long dotDamageTotal;
        private static readonly int[] prevNpcLife = new int[Main.maxNPCs];
        private static readonly int[] tickDirectDmg = new int[Main.maxNPCs];

        public static RaidParseSummary LastParse { get; private set; }

        public static void ResetAll()
        {
            encounterActive = false;
            encounterStartTick = 0;
            currentBossName = "";
            damageBySlot.Clear();
            slotNameCache.Clear();
            slotClassCache.Clear();
            dotDamageTotal = 0;
            Array.Clear(prevNpcLife, 0, prevNpcLife.Length);
            Array.Clear(tickDirectDmg, 0, tickDirectDmg.Length);
        }

        public static void BeginEncounter(Player owner)
        {
            encounterActive = true;
            encounterStartTick = Main.GameUpdateCount;
            currentBossName = FindActiveBossName();
            damageBySlot.Clear();
            dotDamageTotal = 0;
            Array.Clear(prevNpcLife, 0, prevNpcLife.Length);
            Array.Clear(tickDirectDmg, 0, tickDirectDmg.Length);
            RefreshSlotCache(owner);
        }

        public static void RefreshSlotCache(Player owner)
        {
            if (owner != null && owner.active)
            {
                slotNameCache[owner.whoAmI] = string.IsNullOrWhiteSpace(owner.name) ? "Kirito" : owner.name;
                slotClassCache[owner.whoAmI] = "Leader";
            }
            var members = CompanionBridge.GetAllActiveMembers(owner);
            foreach (GuildMember m in members)
            {
                slotNameCache[m.SlotIndex] = m.Name;
                GuildClass cls = GuildWorldData.Instance != null ? GuildWorldData.Instance.GetClass(m) : GuildClass.Summoner;
                slotClassCache[m.SlotIndex] = cls.ToString();
            }
            // Dynamically label Terramate slots even if temporarily KO during parse finish
            for (int who = 0; who < 2; who++)
            {
                int slot = CompanionBridge.GetTerramateBodySlot(who);
                if (slot >= 0 && !slotNameCache.ContainsKey(slot))
                {
                    slotNameCache[slot] = who == 0 ? "Asuna" : "Eugeo";
                    slotClassCache[slot] = "Mage";
                }
            }
        }

        public static void FinishEncounter(Player owner, bool victory, string killedBossName)
        {
            if (!encounterActive)
                return;
            encounterActive = false;
            RefreshSlotCache(owner);

            long total = dotDamageTotal;
            foreach (var kv in damageBySlot)
                total += kv.Value;

            if (total <= 0)
                return;

            uint elapsedTicks = Main.GameUpdateCount >= encounterStartTick ? (Main.GameUpdateCount - encounterStartTick) : 60u;
            double secs = Math.Max(1.0, elapsedTicks / 60.0);

            string bossLabel = !string.IsNullOrWhiteSpace(killedBossName)
                ? killedBossName
                : (!string.IsNullOrWhiteSpace(currentBossName) ? currentBossName : "Boss");

            var rows = new List<RaidParseRow>();
            foreach (var kv in damageBySlot)
            {
                if (kv.Value <= 0) continue;
                int slot = kv.Key;
                string nm;
                string cls;
                if (slot == 255)
                {
                    nm = "Traps / World";
                    cls = "Env";
                }
                else if (slotNameCache.TryGetValue(slot, out string cachedName))
                {
                    nm = cachedName;
                    cls = slotClassCache.TryGetValue(slot, out string cachedCls) ? cachedCls : "Guild";
                }
                else if (slot >= 0 && slot < Main.maxPlayers && Main.player[slot] != null && !string.IsNullOrWhiteSpace(Main.player[slot].name))
                {
                    nm = Main.player[slot].name;
                    cls = slot == Main.myPlayer ? "Leader" : "Guild";
                }
                else if (CompanionBridge.TryGetPalicoSlotName(slot, out string palicoName))
                {
                    nm = palicoName;
                    cls = "Palico";
                }
                else
                {
                    nm = "Ally #" + slot;
                    cls = "Guild";
                }

                rows.Add(new RaidParseRow
                {
                    Name = nm,
                    ClassTag = cls,
                    Damage = kv.Value,
                    Percent = (float)(kv.Value * 100.0 / total),
                    Dps = (int)Math.Round(kv.Value / secs)
                });
            }

            if (dotDamageTotal > 0)
            {
                rows.Add(new RaidParseRow
                {
                    Name = "Debuff DoT",
                    ClassTag = "DoT",
                    Damage = dotDamageTotal,
                    Percent = (float)(dotDamageTotal * 100.0 / total),
                    Dps = (int)Math.Round(dotDamageTotal / secs)
                });
            }

            rows.Sort((a, b) => b.Damage.CompareTo(a.Damage));

            LastParse = new RaidParseSummary
            {
                BossName = bossLabel,
                Victory = victory,
                DurationSeconds = Math.Round(secs, 1),
                TotalDamage = total,
                Rows = rows
            };

            var cfg = GuildAIConfig.Instance;
            if (cfg == null || cfg.ShowRaidDpsParse)
                PrintParseToChat(LastParse);

            AntigravityBridge.Instance?.RequestImmediateExport();
        }

        public static void PrintParseToChat(RaidParseSummary parse)
        {
            if (parse == null || parse.Rows.Count == 0)
            {
                Main.NewText("[Guild] No boss raid parse recorded yet in this session.", new Color(160, 215, 255));
                return;
            }

            int mins = (int)(parse.DurationSeconds / 60.0);
            int remSec = (int)(parse.DurationSeconds % 60.0);
            string timeStr = mins > 0 ? (mins + "m " + remSec.ToString("D2") + "s") : (remSec + "s");
            string outcome = parse.Victory ? "VICTORY" : "ATTEMPT";

            Main.NewText(
                "=== SAO Raid DPS Parse: " + parse.BossName + " [" + outcome + " · " + timeStr + " · " + parse.TotalDamage.ToString("N0") + " dmg] ===",
                parse.Victory ? HeaderVictoryColor : HeaderWipeColor);

            for (int i = 0; i < parse.Rows.Count; i++)
            {
                RaidParseRow r = parse.Rows[i];
                Color col = GuildRowColor;
                if (r.ClassTag == "DoT" || r.ClassTag == "Env") col = DotRowColor;
                else if (i == 0) col = Rank1Color;
                else if (r.ClassTag == "Leader") col = LeaderRowColor;

                string mvp = (i == 0 && r.ClassTag != "DoT" && r.ClassTag != "Env") ? " [MVP]" : "";
                Main.NewText(
                    "#" + (i + 1) + " " + r.Name + " [" + r.ClassTag + "]" + mvp + ": " +
                    r.Damage.ToString("N0") + " (" + r.Percent.ToString("0.0") + "% · " + r.Dps + " DPS)",
                    col);
            }
        }

        public static bool IsTrackedBossOrPart(NPC npc)
        {
            if (npc == null || !npc.active)
                return false;
            if (npc.boss)
                return true;
            if (npc.type >= NPCID.EaterofWorldsHead && npc.type <= NPCID.EaterofWorldsTail)
                return true;
            if (npc.type == NPCID.SkeletronHand || npc.type == NPCID.Creeper ||
                npc.type == NPCID.GolemFistLeft || npc.type == NPCID.GolemFistRight || npc.type == NPCID.GolemHead ||
                npc.type == NPCID.PrimeCannon || npc.type == NPCID.PrimeSaw || npc.type == NPCID.PrimeVice || npc.type == NPCID.PrimeLaser)
                return true;
            if (npc.realLife >= 0 && npc.realLife < Main.maxNPCs)
            {
                NPC root = Main.npc[npc.realLife];
                if (root != null && root.active && root.boss)
                    return true;
            }
            return false;
        }

        private static string FindActiveBossName()
        {
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC n = Main.npc[i];
                if (n != null && n.active && (n.boss || n.type == NPCID.EaterofWorldsHead))
                    return !string.IsNullOrWhiteSpace(n.GivenOrTypeName) ? n.GivenOrTypeName : "Boss";
            }
            return "";
        }

        private static void RecordDirectDamage(NPC npc, int ownerSlot, int damageDone)
        {
            if (!encounterActive || damageDone <= 0 || !IsTrackedBossOrPart(npc))
                return;

            if (string.IsNullOrEmpty(currentBossName) && (npc.boss || npc.type == NPCID.EaterofWorldsHead))
                currentBossName = npc.GivenOrTypeName;

            int slot = (ownerSlot >= 0 && ownerSlot < Main.maxPlayers) ? ownerSlot : 255;
            if (damageBySlot.TryGetValue(slot, out long cur))
                damageBySlot[slot] = cur + damageDone;
            else
                damageBySlot[slot] = damageDone;

            int lifeHolder = (npc.realLife >= 0 && npc.realLife < Main.maxNPCs) ? npc.realLife : npc.whoAmI;
            if (lifeHolder >= 0 && lifeHolder < tickDirectDmg.Length)
                tickDirectDmg[lifeHolder] += damageDone;
        }

        public override void OnHitByItem(NPC npc, Player player, Item item, NPC.HitInfo hit, int damageDone)
        {
            if (Main.dedServ || player == null)
                return;
            RecordDirectDamage(npc, player.whoAmI, damageDone);
        }

        public override void OnHitByProjectile(NPC npc, Projectile projectile, NPC.HitInfo hit, int damageDone)
        {
            if (Main.dedServ || projectile == null)
                return;
            RecordDirectDamage(npc, projectile.owner, damageDone);
        }

        public override void PostAI(NPC npc)
        {
            if (Main.dedServ || !encounterActive || npc == null || npc.whoAmI < 0 || npc.whoAmI >= prevNpcLife.Length)
                return;
            if (!IsTrackedBossOrPart(npc))
                return;
            // Only track life deltas on the life-holding NPC (skip shared-HP segments so we never double-count DoT!)
            if (npc.realLife >= 0 && npc.realLife != npc.whoAmI)
                return;

            int idx = npc.whoAmI;
            int prev = prevNpcLife[idx];
            int cur = Math.Max(0, npc.life);
            if (prev > 0 && cur < prev)
            {
                int drop = prev - cur;
                int unexplained = drop - tickDirectDmg[idx];
                if (unexplained > 0 && unexplained < npc.lifeMax / 4)
                    dotDamageTotal += unexplained;
            }
            prevNpcLife[idx] = cur;
            tickDirectDmg[idx] = 0;
        }
    }
}
