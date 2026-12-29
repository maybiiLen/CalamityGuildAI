# Changelog

## v3.2.0 — Named SAO Raid DPS Parse Leaderboard & Set-Completion Synergy
- **Built-In Named SAO Raid DPS Parse (`RaidDpsTracker.cs` + `/guild dps`):** Tracks real boss & boss-part damage (`OnHitByItem`/`OnHitByProjectile` + DoT delta) across all 7 named slots (`Kirito [Leader]`, `Asuna`, `Eugeo`, `Alice`, `Sinon`, `Yuuki`, `Silica`) — no more `"Disconnected player"` or `"Invalid index: 252"`! Prints a ranked MVP DPS leaderboard in chat on every boss kill/attempt AND exports `lastBossParse` into `CalamityGuildBridge/state.json`.
- **Smarter Armor Gearing (`SlowBrainDirector.cs` + `CalamityProgressionDB.cs`):** Added **Armor Set-Completion Synergy (+3/+6 score bonus)** so teammates prioritize finishing matching armor sets (`Molten`, `Necro`, `Aerospec`, `Obsidian`, `Statigel`) instead of staying mixed, and added **Obsidian Armor** (`PostSkeletron` Summoner set) to the Summoner catalog.
- **Antigravity Bridge Override Lock:** Clicking `[Explore]` on the Quick Bar or running `/guild explore` now preserves active Antigravity biome orders instead of letting periodic Ollama overwrite them.

## v3.1.0 — Auto-Reforge, Antigravity Live Brain Bridge, Quick Buttons & Combat Fixes
- **Autonomous Goblin Tinkerer Reforging (`ReforgeManager.cs`):** Once `NPC.savedGoblin` is true, teammates spend real unfavorited Copper/Silver/Gold/Platinum coins from Magic Storage (with exact change return & configurable `GoldReserveForKirito`, default `25 Gold`) to reforge Weapons, Accessories, and **`ArmorReforge` armor** to top class prefixes (`Warding`/`Menacing`/`Lucky`/`Silent`/`Violent`/`Arcane`/`Dauntless`/`Invigorating` on armor & accessories; `Legendary`/`Unreal`/`Mythical`/`Flawless`/`Lethal`/`Ruthless`/`Godly` on weapons). Voucher-safe, `ResetPrefix`-safe, Calamity `RemoveReforgeRNG`-compatible + `/guild reforge`!
- **Self-Funded Expedition Coin Hauls:** Roaming biome expeditions deposit stage-scaled mob coins into Magic Storage (`25–85s` Pre-HM, `1–4g` HM, `3–10g` Post-ML) alongside mats.
- **Direct Antigravity Live Brain Bridge (`AntigravityBridge.cs`):** Exports live JSON guild state to `CalamityGuildBridge/state.json` every 10s (off-thread) and hot-polls `orders.json` every 1s so Antigravity can directly assign biomes/classes, run guild actions, set priority strategy notes, and post live SAO chat lines straight into Terraria.
- **Quick-Action Micro Button Bar Under Portraits (`UnifiedPortraitBar.cs`):** Added a sleek `20px`-tall slate strip (`[Explore] [Follow] [Rally] [Gear] [Deposit] [Reforge]`) centered right beneath the 6 portraits (follows drag, respects wheel/drag locks, toggleable via `ShowQuickCommandBar`).
- **Smart Continuous Bag & Coin Offload + Auto-Mana-Crystal Crafting:** Both Terramate and MoreAIPlayer companions continuously deposit & sort ores, mats, blocks, Boss Treasure Bags, spare gear, coins (`[50..53]`), and off-class ammo (including Fallen Stars & Gel!) into Magic Storage every cycle + `/guild deposit`. Terramate also consumes crystals from their own backpacks and auto-crafts Mana Crystals (`5× Fallen Star`) from storage so Eugeo maxes at `200/200` Mana!
- **Terramate Boss `Survive/Flee` Idle Stall Fix:** Detoured `CompanionBrain.TrySelect` & `DoFlee` so low-HP Terramate companions immediately drink a healing potion (`HealSelf()`) and stay in `AttackBoss` dodging/attacking instead of freezing at `vel=0 (idle)` during boss fights.
- **Terramate `"Coming back to you"` Explore Fix:** Auto-repairs corrupted `IntentIs(Explore) -> ReturnToPlayer` gambit rules, suppresses `ReturnToPlayer`/`Approach`/`StayNear` while exploring, clears `Task.Done` in `DoReturn`, and widens `PlayerFartherThan` suppression.
- **Seamless Mod-Name Hot-Swap Class Persistence:** `GuildWorldData` automatically infers canon SAO classes (`Asuna`/`Alice` Melee, `Eugeo` Mage, `Sinon` Ranger, `Yuuki` Rogue, `Silica` Summoner) on first world entry if no record exists yet.

## v3.0.0 — SAO Multi-Class Raid Guild
- Added verified 5-class Calamity 2.2.4 + Vanilla 1.4.4 progression database (**854+ verified items**: Melee, Ranger, Mage, Rogue, Summoner + 55 shared accessories + potions + ammo).
- Added `/guild sao` preset (Alice/Melee, Sinon/Ranger with `AnimeOverhaul` vanity, Yuuki/Rogue, Silica/Summoner, Asuna/Melee, Eugeo/Mage), `/guild class`, `/guild rename`, `/guild follow`, `/guild stats`, `/guild rescan`.
- Fixed P0 Magic Storage withdrawal bug (now prefix-aware & strictly unfavorited, with safe `DepositOrDrop` overflow protection).
- Fixed P0 Boss Rally for Terramate (switches Asuna & Eugeo to `Intent.Boss`, clears `WheelCommandsActive` on Phantoms) + added `GuildBossTracker` true victory cheers & 8s delayed auto-gear pass.
- Fixed P0 respawn/manual-recall position snap-back + Terramate `FreezeWatchdog`/`DoReturn` underground pickaxe loop.
- Added 2-step Magic Storage auto-smelting (Ore → Bars → Gear), Terramate permanent crystal/fruit/Demon Heart consumption, Healing/Mana potion & Endless ammo stocking, and Terramate bag auto-offload.
- Upgraded Unified 6-Portrait Top Bar with KO countdown timers, crisp bust portraits, right-edge dynamic flip, and Right-click teleport on all 6 tiles.
- Added persistent `GuildWorldData` (`SaveWorldData`/`LoadWorldData` keyed by `StableId`) and reservoir-sampled `WorldBiomeLocator` with delayed Hardmode rescan.

## v2.0.0 — Whole-World Biome Expeditions & Free Map TP
- Cut all hidden distance/stuck teleport-back traps in MoreAIPlayer and Terramate.
- Added `WorldBiomeLocator` and `WholeWorldNavigator` to send teammates to real biome coordinates across the entire world map.
- Added free Fullscreen Map (`M`) Click-to-TP and `/guild tp <name>`.

## v1.0.0 — Dual-Brain Summoner Guild AI
- Initial release with Fast Brain 320-tile roaming, Boss Rally, Magic Storage auto-gear/craft, Calamity Summoner DB, local Ollama `qwen3:4b` Slow Brain, and Red Team UI.
