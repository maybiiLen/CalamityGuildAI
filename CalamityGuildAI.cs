using System.ComponentModel;
using System.Runtime.Versioning;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

[assembly: TargetFramework(".NETCoreApp,Version=v8.0")]

namespace CalamityGuildAI20
{
    public class CalamityGuildAI20 : Mod
    {
    }

    public class GuildAIConfig : ModConfig
    {
        public override ConfigScope Mode => ConfigScope.ClientSide;

        public static GuildAIConfig Instance => ModContent.GetInstance<GuildAIConfig>();

        [Header("FastBrain")]
        [DefaultValue(true)]
        public bool EnableFreeRoam;

        [DefaultValue(true)]
        public bool WholeWorldRoam;

        [DefaultValue(false)]
        public bool EnableDijkstraTraversal;

        [DefaultValue(true)]
        public bool AllowLegacyGhostTraversal;

        [Range(8, 80)]
        [DefaultValue(42)]
        [Slider]
        public int ExpeditionSpeed;

        [Range(80, 500)]
        [DefaultValue(320)]
        [Slider]
        public int RoamRadiusTiles;

        [DefaultValue(true)]
        public bool EnableBossRally;

        [Range(0, 60)]
        [DefaultValue(30)]
        [Slider]
        public int BossRespawnSeconds;

        [DefaultValue(true)]
        public bool EnableMapReveal;

        [DefaultValue(true)]
        public bool KeepRunningWhenTabbedOut;

        [DefaultValue(true)]
        public bool FreePhantomRaidSlots;

        [Range(4, 12)]
        [DefaultValue(9)]
        [Slider]
        public int MaxRaidPhantoms;

        [Header("LivingWorld")]
        [DefaultValue(true)]
        public bool EnableCalamityRippers;

        [DefaultValue(true)]
        public bool EnableBossDeathSpectate;

        [DefaultValue(true)]
        public bool AutoSpectateOnBossDeath;

        [DefaultValue(true)]
        public bool HideDeathTextWhileSpectating;

        [Range(4, 25)]
        [DefaultValue(10)]
        [Slider]
        public int SpectateCameraSmoothness;

        [DefaultValue(true)]
        public bool EnableLivingWorldBuilder;

        [DefaultValue(true)]
        public bool EnableAllHandsBuildPriority;

        [DefaultValue(true)]
        public bool EnableNpcFinder;

        [DefaultValue(true)]
        public bool EnableGuildFishing;

        [DefaultValue(true)]
        public bool EnableGuildShimmer;

        [DefaultValue(true)]
        public bool EnableRealPlayerKits;

        [DefaultValue(true)]
        public bool AutoFarmBosses;

        [DefaultValue(true)]
        public bool AutoUpgradeMagicStorage;

        [DefaultValue(true)]
        public bool AutoSellObsoleteGear;

        [Header("GuildAutonomy")]
        [DefaultValue(true)]
        public bool EnableBiomeGathering;

        [Range(20, 120)]
        [DefaultValue(45)]
        [Slider]
        public int GatherIntervalSeconds;

        [DefaultValue(true)]
        public bool EnableMagicStorageAutoGear;

        [DefaultValue(true)]
        public bool EnableMagicStorageAutoCraft;

        [DefaultValue(true)]
        public bool EnableAutoCrystalsAndPotions;

        [DefaultValue(true)]
        public bool KiritoFirstCrystalGuard;

        [DefaultValue(true)]
        public bool EnableContinuousBagOffload;

        [DefaultValue(true)]
        public bool EnableAutoReforge;

        [DefaultValue(true)]
        public bool EnableGuildBossBags;

        [DefaultValue(true)]
        public bool EnableNpcShopAutoBuy;

        [Range(0, 500)]
        [DefaultValue(150)]
        [Slider]
        public int MaxGoldPerNpcUpgrade;

        [Range(0, 500)]
        [DefaultValue(25)]
        [Slider]
        public int GoldReserveForKirito;

        [Header("LocalLLMSlowBrain")]
        [DefaultValue(true)]
        public bool EnableAntigravityBridge;

        [DefaultValue(true)]
        public bool EnableOllamaSlowBrain;

        [DefaultValue("http://127.0.0.1:11434")]
        public string OllamaUrl;

        [DefaultValue("qwen3:4b")]
        public string OllamaModel;

        [Range(20, 180)]
        [DefaultValue(45)]
        [Slider]
        public int OllamaIntervalSeconds;

        [Header("OverlayUI")]
        [DefaultValue(true)]
        public bool EnableUnifiedPortraitBar;

        [DefaultValue(true)]
        public bool ShowQuickCommandBar;

        [DefaultValue(true)]
        public bool EnableRedTeamUI;

        [DefaultValue(true)]
        public bool EnableMapClickTeleport;

        [DefaultValue(false)]
        public bool RequireWormholePotion;

        [DefaultValue(true)]
        public bool ShowGuildChatUpdates;

        [DefaultValue(true)]
        public bool ShowRaidDpsParse;
    }
}
