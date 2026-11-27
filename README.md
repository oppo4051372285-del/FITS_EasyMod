# FITS Class Perks & Easy Mod (`FITS_EasyMod` v3.2.2)

> **Note (Made with AI — Heavily Unbalanced / Experimental):**
> This mod was created using AI purely for fun. It is **heavily unbalanced, rough, and incomplete** — not intended to be a serious or well-balanced gameplay overhaul! Anyone is completely free to fork, rebalance, modify, or continue developing it however you like (MIT License).

A **BepInEx 6 (Unity IL2CPP x64)** experimental mod for **Fights in Tight Spaces** that unlocks all starter decks and adds heavily overpowered per-class passive perks, free movement cards, auto-attacks, and themed mechanics for all 8 deck classes.

---

## Features

- **Unlock All Progression Decks**: Unlocks all level/progression-locked starter decks on the Deck Select screen.
- **Per-Class Passive Heal & Free Movement Cards**: Grants per-turn % Max HP healing and free 0-cost `Slip+` movement cards tailored to each of the 8 deck classes (`Balanced`, `Counter`, `Aggressive`, `Trickster`, `Grappler`, `Slasher`, `Gun-Fu`, `Companion`).
- **Counter Striker (The Middle — Limbus Company Inspired)**:
  - Turn-start Block equal to `150%` of Missing HP (`MissingHpBlockRatio = 1.5`).
  - **Vengeance Mark**: Attackers take stacking flat extra damage (`+3` per hit) + Vulnerable (`+50%`).
  - **Vengeance Resonance**: `+2` bonus damage for each Vengeance-Marked enemy currently alive on the board.
  - Free Heavy Counter (`heavy_strike_upgrade`) every turn.
- **Slasher (Blood / Bleed Specialist)**:
  - Adds `+3` Bleeding stacks to all attacks.
  - **Blood Siphon**: Heals `+2` HP and inflicts `+2` bonus Bleed when hitting already-Bleeding enemies.
- **Trickster**: Unused free movement cards convert into Dodge.
- **Uncounterable Auto-Attack**: Automatic range-entry attack cannot be countered by enemies (`AutoAttackNeverCountered = true`).
- **Configurable**: All numbers and toggles can be adjusted in `BepInEx/config/com.antigravity.fits.easymod.cfg` after launching the game once.

---

## Installation

1. Install **BepInEx 6 (Unity.IL2CPP win-x64)** into your `Fights in Tight Spaces` game folder (where `FightsInTightSpaces.exe` is located) and launch the game once so BepInEx generates the `BepInEx/plugins` folder.
2. Download **`FITS_EasyMod_v3.2.2.zip`**.
3. Extract the zip directly into your `Fights in Tight Spaces` root folder so that `FITS_EasyMod.dll` is placed at:
   ```text
   <Game Folder>/BepInEx/plugins/FITS_EasyMod.dll
   ```
4. Launch the game!

---

## Source Code & Contributing
Full C# source code (`Plugin.cs` and `FITS_EasyMod.csproj`) is included in this repository under the **MIT License**. Feel free to fork, rebalance, fix bugs, or build your own mod from it!
