using System;
using Microsoft.Xna.Framework;

namespace CalamityGuildAI16
{
    public enum MicroStance : byte
    {
        Grounded = 0,
        Climbing = 1,
        Flying = 2,
        Swimming = 3
    }

    public enum MicroAction : byte
    {
        Walk = 0,
        StepUp = 1,
        Drop = 2,
        Jump = 3,
        DoubleJump = 4,
        WingFly = 5,
        Swim = 6,
        ClimbRope = 7,
        PlaceRope = 8,
        PlacePlatform = 9,
        PlaceBlock = 10,
        OpenDoor = 11,
        Grapple = 12,
        DigWalk = 13,
        DigDiagUp = 14,
        DigDiagDown = 15,
        DigShaftDown = 16,
        DigShaftUp = 17,
        TeleportPylon = 18,
        TeleportItem = 19
    }

    public enum TileNavClass : byte
    {
        Air = 0,
        SolidDiggable = 1,
        Platform = 2,
        Rope = 3,
        DoorClosed = 4,
        DoorOpen = 5,
        Water = 6,
        Honey = 7,
        Lava = 8,
        Shimmer = 9,
        FallingSand = 10,
        ClearableHazard = 11,
        DangerousHazard = 12,
        Protected = 13,
        Unmineable = 14
    }

    public enum NavStatus : byte
    {
        Idle = 0,
        PlanningMacro = 1,
        PlanningMicro = 2,
        Moving = 3,
        Arrived = 4,
        YieldedToCombat = 5,
        StuckRecovering = 6,
        Recalling = 7,
        Unreachable = 8
    }

    public enum MacroSearchStatus : byte
    {
        None = 0,
        InProgress = 1,
        Found = 2,
        Unreachable = 3
    }

    public enum MicroSearchStatus : byte
    {
        None = 0,
        InProgress = 1,
        Found = 2,
        PartialBest = 3,
        Unreachable = 4
    }

    public struct MicroStep
    {
        public ushort TargetX;      // bottom-left foot tile X (2x3 box is [X..X+1] x [Y-2..Y])
        public ushort TargetY;      // bottom-left foot tile Y
        public ushort AuxX;         // grapple anchor / door / place tile / target pylon X
        public ushort AuxY;         // grapple anchor / door / place tile / target pylon Y
        public MicroAction Action;
        public byte ExpectedTicks;  // step stall timeout budget
        public byte Flags;          // bit 0: TightAlign, bit 1: HoldDownDrop, bit 2: TeleportItemKind (0=Mirror,1=Recall,2=MagicConch,3=DemonConch)
        public byte ExtraData;      // teleport item kind or pylon index
    }

    public struct AgentMobilityProfile
    {
        public float MaxRunSpeed;       // px/tick (base 3.0, Hermes 6.0, Terraspark 6.75)
        public float Gravity;           // px/tick^2 (default 0.4)
        public float JumpSpeed;         // px/tick (per-player recomputed, NOT static Player.jumpSpeed!)
        public int JumpHeightTicks;     // ticks (default 15, jumpBoost 20)
        public int MaxJumpTilesY;       // single-jump vertical tile clearance
        public int MaxJumpHorizTiles;   // single-jump horizontal gap reach
        public int ExtraJumpCount;      // count of enabled ExtraJumps (tML 1.4.4 ExtraJumpLoader)
        public int WingTimeMax;         // effective ticks of wing + rocket*6 flight (9999 if empressBrooch)
        public bool HasInfiniteFlight;  // empressBrooch
        public bool HasWings;
        public bool NoFallDamage;       // noFallDmg || equippedWings != null || slowFall
        public int SafeFallTiles;       // 24 + extraFall (or 96 if NoFallDamage)
        public float HookReachTiles;    // max grapple distance in tiles (0 if no hook)
        public int HookProjType;        // projectile ID of best equipped/inventory hook
        public float HookShootSpeed;    // px/tick
        public int PickPower;           // best pickaxe power
        public int PickUseTime;         // effective ticks per swing (max(1, round(useTime * pickSpeed)))
        public int PickSlot;            // inventory slot index (or -1)
        public bool LavaImmune;         // lavaImmune (Obsidian Skin / lavaproof)
        public int LavaTimeRemaining;   // body.lavaTime ticks
        public bool WaterWalkLava;      // body.waterWalk (Terraspark/Lava Waders: walks on Water+Honey+Lava when !controlDown)
        public bool WaterWalkOnly;      // body.waterWalk2 (Water+Honey ONLY)
        public bool FireWalk;           // body.fireWalk (Obsidian Skull/Terraspark)
        public bool ShimmerImmune;      // body.shimmerImmune
        public bool CanSwim;            // accFlipper || merman || ignoreWater || wingsLogic > 0
        public bool UnlimitedBreath;    // gills || merman || accMerman
        public bool HasSulphurProtect;  // Calamity sulphurskin / diving suit / sulphur armor
        public bool HasPlatforms;       // stack > 0 in bag
        public bool HasRope;            // stack > 0 in bag
        public bool HasSolidBlocks;     // non-lava-death solid bridge blocks in bag
        public bool HasMirror;          // MagicMirror / IceMirror / CellPhone / Shellphone
        public bool HasRecallPotion;    // RecallPotion in bag
        public bool HasMagicConch;      // MagicConch / Shellphone
        public bool HasDemonConch;      // DemonConch / Shellphone
        public bool AllowTerrainEdit;   // false during boss combat or inside protected base!
        public float WalkTicksPerTile;  // 16f / max(3f, MaxRunSpeed)
    }

    public struct ActivePylonNode
    {
        public int TileX;
        public int TileY;
        public int MacroNodeId;
        public int PylonTypeInt;
        public bool Valid;
    }

    public struct NavTelemetrySnapshot
    {
        public string MemberName;
        public int SlotIndex;
        public NavStatus Status;
        public MicroAction CurrentAction;
        public int TargetX;
        public int TargetY;
        public int MacroStepsRemaining;
        public int MicroStepsRemaining;
        public int StuckTier;
        public int PylonHops;
        public int MirrorRecalls;
        public int TilesMined;
        public int AidsPlaced;
    }
}
