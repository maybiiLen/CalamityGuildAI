using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Graphics.Capture;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityGuildAI20
{
    /// <summary>
    /// AI Guild Photographer (Yui / Argo): uses Terraria's native CaptureManager (UI-free tile snapshot)
    /// to capture boss victories, newly completed builds, Trophy Hall milestones, and candid squad shots
    /// directly into CalamityGuildBridge\Album\ + album_index.json so both Kirito and Antigravity can view them!
    /// </summary>
    public class GuildPhotographerSystem : ModSystem
    {
        public static GuildPhotographerSystem Instance { get; private set; }

        private static readonly Color PhotoChatColor = new Color(255, 215, 245);
        private const int CandidIntervalTicks = 21600; // Every ~6 minutes of live play
        private const int MinCooldownTicks = 1200;     // At least 20s between auto-captures
        private const int MaxPendingCopyWaitTicks = 600;

        private string albumDir;
        private string capturesDir;
        private string indexPath;

        private int candidTick;
        private int cooldownTick;
        private int pendingCheckTick;
        private int pendingWaitTicks;
        private string pendingOutputName;
        private string pendingEventType;
        private string pendingCaption;
        private string pendingPhotographer;
        private int pendingTileX;
        private int pendingTileY;

        private sealed class AlbumPhotoEntry
        {
            public string TimestampUtc { get; set; } = "";
            public string Photographer { get; set; } = "";
            public string EventType { get; set; } = "";
            public string Caption { get; set; } = "";
            public string WorldName { get; set; } = "";
            public int TileX { get; set; }
            public int TileY { get; set; }
            public string FileName { get; set; } = "";
            public string FullPath { get; set; } = "";
        }

        private readonly List<AlbumPhotoEntry> albumEntries = new List<AlbumPhotoEntry>();
        public int PhotosTakenThisSession { get; private set; }
        public string AlbumDirectory => albumDir ?? "";

        public override void Load()
        {
            Instance = this;
            try
            {
                albumDir = Path.Combine(Main.SavePath, "CalamityGuildBridge", "Album");
                capturesDir = Path.Combine(Main.SavePath, "Captures");
                indexPath = Path.Combine(albumDir, "album_index.json");
                Directory.CreateDirectory(albumDir);
                LoadExistingIndex();
            }
            catch { }
        }

        public override void Unload()
        {
            Instance = null;
            pendingOutputName = null;
            albumEntries.Clear();
        }

        public override void OnWorldLoad()
        {
            candidTick = 12000; // First candid photo ~2.5 min after entering world
            cooldownTick = 600;
            pendingOutputName = null;
            pendingWaitTicks = 0;
        }

        public override void OnWorldUnload()
        {
            pendingOutputName = null;
            pendingWaitTicks = 0;
        }

        public override void PostUpdateEverything()
        {
            if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                return;

            try
            {
                if (cooldownTick > 0)
                    cooldownTick--;

                // 1. Copy finished CaptureManager PNG into CalamityGuildBridge\Album\ cleanly
                if (!string.IsNullOrEmpty(pendingOutputName))
                {
                    pendingWaitTicks++;
                    if (++pendingCheckTick >= 15)
                    {
                        pendingCheckTick = 0;
                        bool busy = CaptureManager.Instance != null && CaptureManager.Instance.IsCapturing;
                        if (!busy)
                        {
                            TryFinalizePendingCapture();
                        }
                        else if (pendingWaitTicks >= MaxPendingCopyWaitTicks)
                        {
                            pendingOutputName = null;
                            pendingWaitTicks = 0;
                        }
                    }
                    return;
                }

                // 2. Periodic candid album photo (~every 6 min when not mid-boss)
                if (++candidTick >= CandidIntervalTicks)
                {
                    candidTick = 0;
                    if (!FastBrainRoamAndRally.IsBossCombatActive() && cooldownTick <= 0)
                        SnapCandidSquadShot();
                }
            }
            catch { }
        }

        public bool RequestPhotoAt(int centerTileX, int centerTileY, string eventType, string caption, bool manual = false, int widthTiles = 76, int heightTiles = 44)
        {
            if (Main.dedServ || Main.gameMenu || Main.netMode != 0)
                return false;
            if (!manual && cooldownTick > 0)
                return false;
            if (!string.IsNullOrEmpty(pendingOutputName))
                return false;
            if (CaptureManager.Instance == null || CaptureManager.Instance.IsCapturing)
                return false;

            try
            {
                int w = Math.Clamp(widthTiles, 44, 100);
                int h = Math.Clamp(heightTiles, 30, 62);
                int x0 = Math.Clamp(centerTileX - w / 2, 42, Math.Max(42, Main.maxTilesX - 42 - w));
                int y0 = Math.Clamp(centerTileY - h / 2, 42, Math.Max(42, Main.maxTilesY - 42 - h));

                string safeEvent = SanitizeFileToken(eventType, "Shot");
                string safeCap = SanitizeFileToken(caption, "Moment");
                if (safeCap.Length > 28) safeCap = safeCap.Substring(0, 28);
                string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
                string outputName = stamp + "_" + safeEvent + "_" + safeCap;

                CaptureBiome biome = CaptureBiome.DefaultPurity;
                try
                {
                    int ws = Main.waterStyle;
                    if (ws >= 0 && CaptureBiome.BiomesByWaterStyle != null && ws < CaptureBiome.BiomesByWaterStyle.Length && CaptureBiome.BiomesByWaterStyle[ws] != null)
                        biome = CaptureBiome.BiomesByWaterStyle[ws];
                }
                catch { }

                var settings = new CaptureSettings
                {
                    Area = new Rectangle(x0, y0, w, h),
                    UseScaling = true,
                    OutputName = outputName,
                    CaptureEntities = true,
                    Biome = biome,
                    CaptureMech = false,
                    CaptureBackground = true
                };

                CaptureManager.Instance.Capture(settings);

                pendingOutputName = outputName;
                pendingEventType = string.IsNullOrWhiteSpace(eventType) ? "Candid" : eventType;
                pendingCaption = string.IsNullOrWhiteSpace(caption) ? "SAO Guild Memory" : caption;
                pendingPhotographer = PickPhotographerName();
                pendingTileX = centerTileX;
                pendingTileY = centerTileY;
                pendingWaitTicks = 0;
                pendingCheckTick = 0;
                cooldownTick = MinCooldownTicks;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool SnapAroundPlayerOrSpectated(Player owner, string caption)
        {
            if (owner == null || !owner.active)
                return false;
            Vector2 center = owner.Center;
            string subject = owner.name;

            if (BossSpectateSystem.IsSpectating && BossSpectateSystem.WatchedSlot >= 0 && BossSpectateSystem.WatchedSlot < Main.maxPlayers)
            {
                Player watched = Main.player[BossSpectateSystem.WatchedSlot];
                if (watched != null && watched.active)
                {
                    center = watched.Center;
                    subject = watched.name;
                }
            }

            string cap = !string.IsNullOrWhiteSpace(caption) ? caption : ("Snapshot_" + subject);
            return RequestPhotoAt((int)(center.X / 16f), (int)(center.Y / 16f), "Manual", cap, manual: true);
        }

        public void OnBossVictory(string bossName, Vector2 focusWorld)
        {
            int tx = Math.Clamp((int)(focusWorld.X / 16f), 60, Main.maxTilesX - 60);
            int ty = Math.Clamp((int)(focusWorld.Y / 16f), 60, Main.maxTilesY - 60);
            RequestPhotoAt(tx, ty, "BossVictory", "Defeated " + (string.IsNullOrWhiteSpace(bossName) ? "Boss" : bossName), manual: true, widthTiles: 84, heightTiles: 48);
        }

        public void OnBuildCompleted(string title, int originX, int originY)
        {
            RequestPhotoAt(originX + 18, originY - 6, "BuildComplete", string.IsNullOrWhiteSpace(title) ? "New Build" : title, manual: false, widthTiles: 80, heightTiles: 46);
        }

        private void SnapCandidSquadShot()
        {
            Player owner = Main.LocalPlayer;
            if (owner == null || !owner.active)
                return;

            var members = CompanionBridge.GetAllActiveMembers(owner);
            Player target = owner;
            string cap = "Base_Life";

            if (members.Count > 0)
            {
                // Prefer a companion actively building, fishing, or exploring far away!
                var interesting = new List<GuildMember>();
                for (int i = 0; i < members.Count; i++)
                {
                    GuildMember m = members[i];
                    if (m.Body != null && m.Body.active && !m.Body.dead)
                        interesting.Add(m);
                }
                if (interesting.Count > 0)
                {
                    GuildMember chosen = interesting[Main.rand.Next(interesting.Count)];
                    target = chosen.Body;
                    string goal = SlowBrainDirector.Instance != null ? SlowBrainDirector.Instance.GetGoalDisplayName("", chosen.Name) : "Exploring";
                    cap = chosen.Name + "_" + goal;
                }
            }

            RequestPhotoAt((int)(target.Center.X / 16f), (int)(target.Center.Y / 16f), "Candid", cap, manual: false);
        }

        private void TryFinalizePendingCapture()
        {
            string outName = pendingOutputName;
            string ev = pendingEventType;
            string cap = pendingCaption;
            string photog = pendingPhotographer;
            int tx = pendingTileX;
            int ty = pendingTileY;

            try
            {
                string srcPng = Path.Combine(capturesDir, outName + ".png");
                if (!File.Exists(srcPng))
                {
                    if (pendingWaitTicks >= 180)
                    {
                        pendingOutputName = null;
                        pendingWaitTicks = 0;
                    }
                    return;
                }

                Directory.CreateDirectory(albumDir);
                string dstPng = Path.Combine(albumDir, outName + ".png");
                File.Copy(srcPng, dstPng, true);

                var entry = new AlbumPhotoEntry
                {
                    TimestampUtc = DateTime.UtcNow.ToString("o"),
                    Photographer = photog,
                    EventType = ev,
                    Caption = cap,
                    WorldName = Main.worldName ?? "",
                    TileX = tx,
                    TileY = ty,
                    FileName = outName + ".png",
                    FullPath = dstPng
                };

                albumEntries.Add(entry);
                if (albumEntries.Count > 250)
                    albumEntries.RemoveRange(0, albumEntries.Count - 250);
                SaveIndex();

                PhotosTakenThisSession++;

                var cfg = GuildAIConfig.Instance;
                if (cfg == null || cfg.ShowGuildChatUpdates)
                {
                    Main.NewText(
                        "[Photo] " + photog + " snapped \"" + cap + "\" -> CalamityGuildBridge\\Album\\" + outName + ".png!",
                        PhotoChatColor);
                }

                pendingOutputName = null;
                pendingWaitTicks = 0;
            }
            catch
            {
                if (pendingWaitTicks >= 180)
                {
                    pendingOutputName = null;
                    pendingWaitTicks = 0;
                }
            }
        }

        private static string PickPhotographerName()
        {
            Player owner = Main.LocalPlayer;
            if (owner != null && owner.active)
            {
                var members = CompanionBridge.GetAllActiveMembers(owner);
                string[] preferred = new string[] { "Yui", "Argo", "Silica", "Asuna" };
                for (int p = 0; p < preferred.Length; p++)
                {
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i].Body != null && members[i].Body.active && !members[i].Body.dead &&
                            string.Equals(members[i].Name, preferred[p], StringComparison.OrdinalIgnoreCase))
                        {
                            return members[i].Name;
                        }
                    }
                }
                if (members.Count > 0)
                    return members[0].Name;
            }
            return "Yui";
        }

        private static string SanitizeFileToken(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return fallback;
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (char.IsLetterOrDigit(c))
                    sb.Append(c);
                else if (c == ' ' || c == '-' || c == '_')
                    sb.Append('_');
            }
            string s = sb.ToString().Trim('_');
            while (s.Contains("__"))
                s = s.Replace("__", "_");
            return string.IsNullOrEmpty(s) ? fallback : s;
        }

        private void LoadExistingIndex()
        {
            try
            {
                albumEntries.Clear();
                if (!string.IsNullOrEmpty(indexPath) && File.Exists(indexPath))
                {
                    string json = File.ReadAllText(indexPath, Encoding.UTF8);
                    var loaded = JsonSerializer.Deserialize<List<AlbumPhotoEntry>>(json);
                    if (loaded != null)
                        albumEntries.AddRange(loaded);
                }
            }
            catch { }
        }

        private void SaveIndex()
        {
            try
            {
                if (string.IsNullOrEmpty(indexPath))
                    return;
                string json = JsonSerializer.Serialize(albumEntries, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(indexPath, json, Encoding.UTF8);
            }
            catch { }
        }
    }
}
