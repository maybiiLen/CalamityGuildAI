# Calamity Guild AI (Dual-Brain SAO Multi-Class Raid Guild)

A custom **tModLoader (1.4.4)** mod that turns **MoreAIPlayer (Phantom Companions)** + **Terramate (AICompanion)** + **Magic Storage** + **Calamity Mod (v2.2.4)** into a living, autonomous **6-AI-guildmate RPG raid simulation** — powered by a **60 FPS Fast Brain** and an async **Local Ollama Slow Brain (`qwen3:4b`)**.

---

## Features

### 1. Fast Brain (60 FPS Whole-World Expeditions & Boss Rally)
- **Zero-Leash Whole-World Expeditions:** Removes hidden leash/teleport-back traps across both **MoreAIPlayer** (`9` hooks) and **Terramate** (`8` hooks).
- **Real World Biome Scanner (`WorldBiomeLocator`):** Reservoir-samples your entire `8,400 × 2,400` world to find real coordinates for Floating Islands, Underground Jungle, Calamity Sunken Sea, Evil Caverns, Dungeon, Underworld, Tundra, Hallow, Abyss, Astral Infection, and unexplored Surface/Oceans — automatically rescanning when Hardmode triggers.
- **Passive Fog-of-War Reveal:** Teammates uncover your real World Map & Minimap as they travel.
- **Instant Boss Rally & True Victory Celebration:** The moment any boss spawns, all 6 teammates warp straight onto you from anywhere in the world, Phantoms switch to **Attack**, and Terramate companions switch directly to **`Intent.Boss`**. On a verified boss kill (`GlobalNPC.OnKill`), the squad celebrates via Ollama and triggers a delayed 8-second Magic Storage gear pass after you open Treasure Bags.

### 2. Full 5-Class Calamity 2.2.4 Progression DB (854+ Verified Items)
- Supports **Melee**, **Ranger**, **Mage**, **Rogue** (Calamity Stealth Strikes — all 96 non-consumable Rogue weapons), and **Summoner** (including **Calamity Simple Whip Addon**) from Early Pre-HM all the way to Post-Exo/Calamitas Endgame.
- **One-Click SAO Raid Squad (`/guild sao`):** Renames all 4 Phantoms, strips random outfit clutter, applies official **`AnimeOverhaul` Sinon** vanity + custom SAO hair/vanity sprites for **Alice (Melee)**, **Sinon (Ranger)**, **Yuuki (Rogue)**, and **Silica (Summoner)**, and sets **Asuna (Melee)** + **Eugeo (Mage)**.

### 3. Autonomous Gathering, 2-Step Auto-Smelting & Magic Storage Self-Gearing
- **Progression & Pickaxe-Gated Biome Gathering:** Roaming teammates (>35 tiles away) deposit real stage- & pickaxe-gated biome materials directly into your **Magic Storage Heart** (with Crimson/Corruption parity).
- **Prefix-Aware, Strictly Unfavorited Auto-Equip:** Grabs the highest-value prefixed unfavorited gear (`Ruthless`, `Warding`, `Menacing`, `Unreal`, `Mythical`, etc.) for each member's class while **never touching Kirito's Favorited items** and returning swapped-out gear safely to storage.
- **2-Step Auto-Smelting & Crafting:** Uses `Main.recipe[]` + `TECraftingAccess` stations (including Magic Storage Combined Stations) to smelt raw Ore → Bars and craft next-tier class armor, weapons, pickaxes, and accessories.
- **Vitals, Potions, Ammo & Bag Offload:** Terramate companions auto-consume unfavorited Life/Mana Crystals, Life Fruits, and Demon Hearts (with a Kirito-first reserve guard) and offload full backpacks; all 6 stock Healing/Mana potions (keeping a 10-potion reserve for you); Rangers auto-equip Endless Quiver/Musket Pouch or tiered ammo.

### 4. Local Ollama Slow Brain (`qwen3:4b`)
- Runs off-thread via `http://127.0.0.1:11434/api/chat` with strict JSON Schema output (`~1.7s` latency on RTX 4070, zero FPS impact, seamless deterministic fallback if Ollama is closed).
- Coordinates non-overlapping biome goals and posts live in-character guild updates and boss victory cheers.

### 5. Unified 6-Portrait Top Bar, Red Team UI & Free Map Teleport
- **Unified 6-Portrait Top Bar:** Hides Terramate's separate floating bar and merges Asuna & Eugeo as pixel-matched `54×54` portraits right alongside your 4 Phantoms — complete with dark-red `KO Xs` respawn timers, dynamic right-edge flip, **Left-click** panel toggle, and **Right-click ANY of the 6 portraits** for instant teleport!
- **Free Fullscreen Map (`M`) Click-to-TP:** Left-click any teammate's icon on the map to safely Wormhole straight to open air beside them (optional `Require Wormhole Potion` toggle in Mod Config).

---

## Commands

| Command | Action |
|---|---|
| `/guild` | Live roster, current Calamity stage, Ollama status, Magic Storage status, biome & gear |
| `/guild sao` *(or `/guild sao vanity`)* | Apply SAO names, sprites, 5-class roster & immediate gear pass |
| `/guild explore` | Unleash all 6 teammates across the whole world |
| `/guild follow` | Recall & switch all 6 to combat-follow you |
| `/guild tp <name>` | Free safe Wormhole teleport to a teammate |
| `/guild class <name> <class>` | Change class (`melee`, `ranger`, `mage`, `rogue`, `summoner`) |
| `/guild rename <old> <new>` | Live-rename any Phantom or Terramate teammate |
| `/guild gear` | Run an immediate Magic Storage equip/smelt/crystal pass |
| `/guild think` | Trigger an immediate Ollama Slow Brain plan & chat update |
| `/guild stats` | View persisted boss kills, mats gathered, upgrades, crafts & crystals |
| `/guild rally` | Warp all 6 teammates to you immediately |
| `/guild rescan` | Re-scan all biomes across the world map |

---

## Installation
1. Download the latest `CalamityGuildAI3.tmod` from [**Releases**](../../releases).
2. Drop it into `Documents/My Games/Terraria/tModLoader/Mods/`.
3. Recommended companion mods: `CalamityMod`, `MagicStorage`, `MoreAIPlayer`, `AICompanion` (Terramate), `CalamitySimpleWhipAddon`, `AnimeOverhaul`.
4. *(Optional for LLM Slow Brain)* Install [Ollama](https://ollama.com/) and run `ollama pull qwen3:4b`.
