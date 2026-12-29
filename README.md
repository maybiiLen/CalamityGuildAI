# Calamity Guild AI (Dual-Brain SAO Multi-Class Raid Guild)

A custom **tModLoader (1.4.4)** mod that turns **MoreAIPlayer (Phantom Companions)** + **Terramate (AICompanion)** + **Magic Storage** + **Calamity Mod (v2.2.4)** into a living, autonomous **6-AI-guildmate RPG raid simulation** — powered by a **60 FPS Fast Brain** and an async **Local Ollama Slow Brain (`qwen3:4b`)**.

---

## Features

### 1. Fast Brain (60 FPS Whole-World Expeditions & Boss Rally)
- **Zero-Leash Whole-World Expeditions:** Removes hidden leash/teleport-back traps across both **MoreAIPlayer** (`9` hooks) and **Terramate** (`10` hooks, including boss `Survive/Flee` idle stall fix & `"Coming back to you"` Explore fix).
- **Real World Biome Scanner (`WorldBiomeLocator`):** Reservoir-samples your entire `8,400 × 2,400` world to find real coordinates for Floating Islands, Underground Jungle, Calamity Sunken Sea, Evil Caverns, Dungeon, Underworld, Tundra, Hallow, Abyss, Astral Infection, and unexplored Surface/Oceans — automatically rescanning when Hardmode triggers.
- **Passive Fog-of-War Reveal:** Teammates uncover your real World Map & Minimap as they travel.
- **Instant Boss Rally & True Victory Celebration:** The moment any boss spawns, all 6 teammates warp straight onto you from anywhere in the world, Phantoms switch to **Attack**, and Terramate companions switch directly to **`Intent.Boss`**. On a verified boss kill (`GlobalNPC.OnKill`), the squad celebrates via Ollama and triggers a delayed 8-second Magic Storage gear pass after you open Treasure Bags.

### 2. Full 5-Class Modpack Progression DB (1,060+ Verified Items)
- Supports **Melee**, **Ranger**, **Mage**, **Rogue** (Calamity Stealth Strikes — all 96 non-consumable Rogue weapons), and **Summoner** across **Vanilla + Calamity 2.2.4 + CalamitySimpleWhipAddon + Clamity + CalamityHunt + AlchemistNPCLite**, from Early Pre-HM all the way to Post-Exo/Calamitas/Goozma Endgame.
- **One-Click SAO Raid Squad (`/guild sao`):** Renames all 4 Phantoms, strips random outfit clutter, applies official **`AnimeOverhaul` Sinon** vanity + custom SAO hair/vanity sprites for **Alice (Melee)**, **Sinon (Ranger)**, **Yuuki (Rogue)**, and **Silica (Summoner)**, and sets **Asuna (Melee)** + **Eugeo (Mage)**.

### 3. Live Town NPC Shopping, Depth-3 In-Place Upgrades, Boss Bags & Auto-Reforging
- **Live Town NPC Shopping (`/guild shops`):** Scans every alive Town NPC (including **`AlchemistNPCLite`** Tinkerer/YoungBrewer/Jeweler, **`CalamityMod`** Bandit/Sea King/Archmage, **Witch Doctor**, **Goblin Tinkerer**, **Arms Dealer**, **Traveling Merchant**) using exact live unlock conditions & prices — buying direct upgrades and missing crafting ingredients with unfavorited Magic Storage coins (above `GoldReserveForKirito`).
- **Depth-3 In-Place Equipped Upgrade Crafting:** Combines equipped gear + Magic Storage mats + Town NPC ingredients to craft multi-step trees like **`Spectre → Lightning → Frostspark → Terraspark Boots`** and **`Cobalt → Obsidian → Ankh Shield`** atomically with zero item loss or dupes.
- **Authentic Guild Boss Treasure Bags & Self-Opening:** Every Expert/Master boss kill grants all 6 guildmates 1 authentic Boss Treasure Bag each, silently opened straight into Magic Storage (zero floor clutter, never touching Kirito's bags!) right before the 8s post-boss auto-gear pass!
- **Progression-Gated Gathering, Buff Combos & Auto-Reforging:** Roaming teammates bank mats + stage-scaled mob coins; all 6 continuously offload & sort bags; Asuna & Eugeo auto-consume crystals (crafting Mana Crystals from Fallen Stars) and stock `AlchemistNPCLite` Buff Combinations & `UltimaCake`; once Goblin Tinkerer is rescued, teammates auto-reforge Weapons, Accessories & **`ArmorReforge` armor** to top class prefixes!

### 4. Direct Antigravity Live Brain Bridge + Local Ollama Slow Brain (`qwen3:4b`)
- **Antigravity Live Brain Bridge:** Exports live guild state to `CalamityGuildBridge/state.json` every 10s and polls `orders.json` every 1s so Antigravity can directly orchestrate biome assignments, actions, priority notes, and live in-character SAO chat.
- **Local Ollama Fallback (`qwen3:4b`):** Runs off-thread via `http://127.0.0.1:11434/api/chat` with strict JSON Schema output (`~1.7s` latency on RTX 4070, zero FPS impact, seamless deterministic fallback if Ollama is closed).

### 5. Unified 6-Portrait Top Bar, Quick-Action Micro Bar, Red Team UI & Free Map Teleport
- **Unified 6-Portrait Top Bar + Quick Buttons:** Hides Terramate's separate floating bar and merges Asuna & Eugeo as pixel-matched `54×54` portraits right alongside your 4 Phantoms — with KO timers, Left-click panel toggle, Right-click teleport, AND a sleek `[Explore] [Follow] [Rally] [Gear] [Deposit] [Reforge]` micro bar right underneath!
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
| `/guild gear` | Run an immediate Magic Storage equip/smelt/crystal/reforge pass |
| `/guild deposit` | Instantly deposit & sort all 6 guildmates' bags & coins into Magic Storage |
| `/guild reforge` | Run an immediate Goblin Tinkerer reforge pass (Weapons + Accs + ArmorReforge) |
| `/guild shops` | Inspect all alive Town NPC vendors & notable buyable gear/ingredients |
| `/guild dps` | Reprint the latest named SAO Raid DPS Parse Leaderboard |
| `/guild think` | Trigger an immediate Ollama Slow Brain plan & chat update |
| `/guild stats` | View persisted boss kills, mats gathered, upgrades, crafts, reforges & crystals |
| `/guild rally` | Warp all 6 teammates to you immediately |
| `/guild rescan` | Re-scan all biomes across the world map |

---

## Installation
1. Download the latest `.tmod` (`CalamityGuildAI6.tmod` for v3.3.0) from [**Releases**](../../releases).
2. Drop it into `Documents/My Games/Terraria/tModLoader/Mods/`.
3. Recommended companion mods: `CalamityMod`, `MagicStorage`, `MoreAIPlayer`, `AICompanion` (Terramate), `CalamitySimpleWhipAddon`, `AnimeOverhaul`, `ArmorReforge`.
4. *(Optional for LLM Slow Brain)* Install [Ollama](https://ollama.com/) and run `ollama pull qwen3:4b`.
