# Changelog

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
