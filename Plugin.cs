using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using FITS.Abilities;
using FITS.Actions;
using FITS.AI;
using FITS.Board;
using FITS.Deck;
using FITS.Effects;
using FITS.Entities;
using FITS.Session;
using FITS.UI;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace FITS_EasyMod
{
    public enum DeckClass
    {
        Balanced,
        Counter,
        Aggressive,
        Trickster,
        Grappler,
        Slasher,
        GunFu,
        Companion
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BasePlugin
    {
        public const string PluginGuid = "com.antigravity.fits.easymod";
        public const string PluginName = "FITS Class Perks & Easy Mod";
        public const string PluginVersion = "3.2.2";

        internal static ManualLogSource LogInstance;

        // Deck Unlocker
        internal static ConfigEntry<bool> UnlockAllProgressionDecks;

        // Per-Class Heal % and Free Move Cards
        internal static readonly Dictionary<DeckClass, ConfigEntry<int>> ClassHealPercent = new();
        internal static readonly Dictionary<DeckClass, ConfigEntry<int>> ClassFreeMoves = new();

        // Counter Striker Perks (The Middle — Limbus Company)
        internal static ConfigEntry<float> CounterMissingHpBlockRatio;
        internal static ConfigEntry<int> CounterVengeanceExtraDamageTaken;
        internal static ConfigEntry<int> CounterDamagePerMarkedEnemy;
        internal static ConfigEntry<string> CounterAbilityId;

        // Slasher Perks (Blood / Bleed Specialist)
        internal static ConfigEntry<int> SlasherBleedOnAttack;
        internal static ConfigEntry<int> SlasherBloodSiphonHeal;
        internal static ConfigEntry<int> SlasherBonusBleedOnBleedingTarget;

        // Auto-Attack Perks
        internal static ConfigEntry<bool> AutoAttackNeverCountered;

        // Runtime state per board
        internal static readonly Dictionary<int, int> LastEnemyTileByEntityIndex = new();
        internal static readonly HashSet<int> MiddleMarkedEnemies = new();
        internal static int LastTrackedBoardId = -1;
        internal static int AccumulatedBoardDamageBonus = 0;
        internal static int LastTricksterDodgeTurn = -1;

        public override void Load()
        {
            LogInstance = Log;

            UnlockAllProgressionDecks = Config.Bind(
                "0. General",
                "UnlockAllProgressionDecks",
                true,
                "Unlocks all progression/level-locked starter decks on the Deck Select screen.");

            BindClassStats(DeckClass.Counter,    0,  1, "Counter Striker (The Middle): 0% heal, 1 free move");
            BindClassStats(DeckClass.Slasher,    0,  2, "Slasher (Blood): 0% passive heal (uses Blood Siphon), 2 free moves");
            BindClassStats(DeckClass.Trickster,  10, 3, "Trickster: 10% heal, 3 free moves (unused -> Dodge)");
            BindClassStats(DeckClass.Grappler,   20, 1, "Grappler: 20% heal, 1 free move");
            BindClassStats(DeckClass.Aggressive, 10, 2, "Aggressive: 10% heal, 2 free moves");
            BindClassStats(DeckClass.Balanced,   15, 2, "Balanced: 15% heal, 2 free moves");
            BindClassStats(DeckClass.GunFu,      10, 2, "Gun-Fu: 10% heal, 2 free moves");
            BindClassStats(DeckClass.Companion,  20, 2, "K-9 / Support: 20% heal (player & companion), 2 free moves");

            CounterMissingHpBlockRatio = Config.Bind(
                "2. Counter Class (The Middle)",
                "MissingHpBlockRatio",
                1.5f,
                "Block gained at turn start as a multiplier of missing HP (default: 1.5 = 150%).");

            CounterVengeanceExtraDamageTaken = Config.Bind(
                "2. Counter Class (The Middle)",
                "VengeanceExtraDamageTakenPerHit",
                3,
                "Stacking flat extra damage taken debuff applied to any enemy that attacks the Counter player (plus Vulnerable +50%).");

            CounterDamagePerMarkedEnemy = Config.Bind(
                "2. Counter Class (The Middle)",
                "VengeanceResonanceDamagePerMarked",
                2,
                "Bonus Damage gained for each Vengeance-Marked enemy currently alive on the board (default: +2 per marked enemy).");

            CounterAbilityId = Config.Bind(
                "2. Counter Class (The Middle)",
                "HeavyCounterAbilityId",
                "heavy_strike_upgrade",
                "Ability ID used for the Counter class's free Heavy Counter every turn.");

            SlasherBleedOnAttack = Config.Bind(
                "3. Slasher Class (Blood)",
                "BleedAddedPerAttack",
                3,
                "Bleeding stacks added to all of Slasher's attacks (default: +3).");

            SlasherBloodSiphonHeal = Config.Bind(
                "3. Slasher Class (Blood)",
                "BloodSiphonHealOnBleedingHit",
                2,
                "HP healed whenever Slasher damages an enemy that is already Bleeding (default: +2 HP).");

            SlasherBonusBleedOnBleedingTarget = Config.Bind(
                "3. Slasher Class (Blood)",
                "ExtraBleedOnBleedingTarget",
                2,
                "Extra Bleeding inflicted whenever Slasher hits an already-Bleeding enemy (default: +2).");

            AutoAttackNeverCountered = Config.Bind(
                "4. Auto Attack",
                "CannotBeCountered",
                true,
                "Prevents enemies from counter-attacking when hit by the automatic range-entry attack.");

            var harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(ModPatches));

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded successfully!");
        }

        private void BindClassStats(DeckClass deckClass, int defaultHealPct, int defaultFreeMoves, string desc)
        {
            ClassHealPercent[deckClass] = Config.Bind(
                "1. Class Heal & Move",
                $"{deckClass}_HealPercent",
                defaultHealPct,
                $"{desc} — % of Max HP healed per turn.");

            ClassFreeMoves[deckClass] = Config.Bind(
                "1. Class Heal & Move",
                $"{deckClass}_FreeMoveCards",
                defaultFreeMoves,
                $"{desc} — Free 0-cost Slip+ cards granted per turn.");
        }
    }

    public static class ModPatches
    {
        private static readonly Color MiddlePurpleAura = new Color(0.62f, 0.12f, 0.96f, 1.0f);
        private static readonly Color MiddlePurpleUI = new Color(0.76f, 0.28f, 1.0f, 1.0f);
        private static readonly Color SlasherCrimsonAura = new Color(0.88f, 0.08f, 0.14f, 1.0f);
        private static readonly Color SlasherCrimsonUI = new Color(1.0f, 0.22f, 0.28f, 1.0f);

        /// <summary>
        /// Unlocks all progression/level-locked starter decks when opening the Deck Select screen.
        /// </summary>
        [HarmonyPatch(typeof(DeckSelectUISystem), nameof(DeckSelectUISystem.Setup))]
        [HarmonyPrefix]
        public static void DeckSelectUISystem_Setup_Prefix()
        {
            try
            {
                if (!Plugin.UnlockAllProgressionDecks.Value) return;
                var deckSys = DeckDataSystem.Instance;
                if (deckSys == null) return;

                int unlockedCount = 0;
                if (deckSys.decks != null)
                {
                    for (int i = 0; i < deckSys.decks.Length; i++)
                    {
                        var d = deckSys.decks[i];
                        if (d != null && d.UnlockLevel > 0)
                        {
                            d.UnlockLevel = 0;
                            unlockedCount++;
                        }
                    }
                }
                if (deckSys.allDecks != null)
                {
                    for (int i = 0; i < deckSys.allDecks.Count; i++)
                    {
                        var d = deckSys.allDecks[i];
                        if (d != null && d.UnlockLevel > 0)
                        {
                            d.UnlockLevel = 0;
                            unlockedCount++;
                        }
                    }
                }

                if (unlockedCount > 0)
                {
                    Plugin.LogInstance?.LogInfo($"[Deck Unlocker] Unlocked {unlockedCount} progression-locked starter deck entries!");
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in DeckSelectUISystem_Setup_Prefix: {ex}");
            }
        }

        private static DeckClass DetectCurrentDeckClass(out string debugDeckLabel)
        {
            debugDeckLabel = "Unknown/Balanced";
            try
            {
                var sessionSys = SessionSystem.Instance;
                var deckSys = DeckDataSystem.Instance;
                if (sessionSys == null || deckSys == null) return DeckClass.Balanced;

                var session = sessionSys.CurrentSession;
                if (session == null) return DeckClass.Balanced;

                int lookupIdx = deckSys.GetDeckLookupIndexForHashedID(session.DeckHashedID);
                if (lookupIdx < 0) return DeckClass.Balanced;

                var deck = deckSys.GetDeckForLookupIndex(lookupIdx);
                if (deck == null) return DeckClass.Balanced;

                string id = deck.ID ?? "";
                string name = "";
                try { name = deck.GetNameForCurrentLanguage() ?? ""; } catch { }

                debugDeckLabel = $"{id} ({name})";
                string combined = (id + " " + name).ToLowerInvariant();

                if (combined.Contains("counter") || combined.Contains("kont") || combined.Contains("contre"))
                    return DeckClass.Counter;
                if (combined.Contains("aggressive") || combined.Contains("brawler"))
                    return DeckClass.Aggressive;
                if (combined.Contains("trickster"))
                    return DeckClass.Trickster;
                if (combined.Contains("grappler"))
                    return DeckClass.Grappler;
                if (combined.Contains("slasher") || combined.Contains("knife") || combined.Contains("blade") || combined.Contains("kendo"))
                    return DeckClass.Slasher;
                if (combined.Contains("gun") || combined.Contains("weapon") || combined.Contains("pistol"))
                    return DeckClass.GunFu;
                if (combined.Contains("dog") || combined.Contains("k9") || combined.Contains("k-9") || combined.Contains("support"))
                    return DeckClass.Companion;

                return DeckClass.Balanced;
            }
            catch
            {
                return DeckClass.Balanced;
            }
        }

        private static bool ClassHasAutoAttack(DeckClass deckClass, out string autoAttackAbilityId)
        {
            switch (deckClass)
            {
                case DeckClass.Balanced:
                    autoAttackAbilityId = "quick_strike";
                    return true;
                case DeckClass.Aggressive:
                    autoAttackAbilityId = "heavy_strike_upgrade";
                    return true;
                case DeckClass.Grappler:
                    autoAttackAbilityId = "front_kick_upgrade";
                    return true;
                case DeckClass.Slasher:
                    autoAttackAbilityId = "quick_strike";
                    return true;
                case DeckClass.Companion:
                    autoAttackAbilityId = "quick_strike";
                    return true;
                case DeckClass.Counter:
                case DeckClass.Trickster:
                case DeckClass.GunFu:
                default:
                    autoAttackAbilityId = null;
                    return false;
            }
        }

        private static string ResolveValidAbilityId(string preferredId, string fallback1, string fallback2 = "quick_strike")
        {
            var ads = AbilityDataSystem.Instance;
            if (ads == null) return preferredId;

            foreach (var id in new[] { preferredId, fallback1, fallback2 })
            {
                if (string.IsNullOrWhiteSpace(id)) continue;
                int hash = ads.GetAbilityHashedIdFromUniqueStringId(id);
                if (hash != AbilityDataSystem.INVALID_HASH_ID && ads.GetAbilityForHashedId(hash) != null)
                    return id;
            }
            return fallback2;
        }

        private static void ApplyStatusHelper(
            BoardSystem.Board board,
            int entityIdx,
            string statusId,
            EntityStatusData.StatusTypeEnum type,
            EntityStatusData.StatusConsumeTypeEnum consumeType,
            EntityStatusData.ApplyTypeEnum applyType,
            int turns,
            int uses,
            EntityStatusData.Param param = null)
        {
            Il2CppReferenceArray<EntityStatusData.Param> paramsArr = null;
            if (param != null)
            {
                paramsArr = new Il2CppReferenceArray<EntityStatusData.Param>(1);
                paramsArr[0] = param;
            }

            var def = new EntityStatusDefinition
            {
                StatusID = statusId,
                Type = type,
                ConsumeType = consumeType,
                ApplyType = applyType,
                Turns = turns,
                Uses = uses,
                Params = paramsArr
            };

            board.ApplyStatus(entityIdx, def);
        }

        private static void TryPlayVisualEffectOnEntity(BoardSystem.Board board, EntityData entity, string effectId, bool screenshake)
        {
            try
            {
                var vfx = VisualEffectsSystem.Instance;
                if (vfx == null || board?.Tiles == null) return;
                if (entity.TileIndex < 0 || entity.TileIndex >= board.Tiles.Length) return;

                Vector3 pos = board.Tiles[entity.TileIndex].WorldCentre + new Vector3(0f, 1.0f, 0f);
                var req = new VisualEffectsSystem.EffectRequest
                {
                    ID = effectId,
                    Position = pos,
                    Euler = Vector3.zero,
                    OverrideAliveTime = 1.2f,
                    Screenshake = screenshake,
                    EntityHit = true,
                    DamageCaused = true
                };
                vfx.ShowVisualEffect(req);
            }
            catch { }
        }

        /// <summary>
        /// Runs at the start of Round 1 (combat start) and at the start of every subsequent round.
        /// </summary>
        [HarmonyPatch(typeof(BoardSystem), nameof(BoardSystem.SetupBoardForNewTurn))]
        [HarmonyPostfix]
        public static void BoardSystem_SetupBoardForNewTurn_Postfix(BoardSystem __instance)
        {
            if (__instance == null) return;
            var board = __instance.CurrentBoard;
            if (board == null || !board.Valid || board.Entities == null) return;

            int playerIdx = __instance.GetPlayerEntityIndex();
            if (playerIdx < 0 || playerIdx >= board.Entities.Length) return;

            if (board.ID != Plugin.LastTrackedBoardId)
            {
                Plugin.LastTrackedBoardId = board.ID;
                Plugin.AccumulatedBoardDamageBonus = 0;
                Plugin.LastTricksterDodgeTurn = -1;
                Plugin.MiddleMarkedEnemies.Clear();
                Plugin.LastEnemyTileByEntityIndex.Clear();
            }

            DeckClass deckClass = DetectCurrentDeckClass(out string deckLabel);
            int healPct = Plugin.ClassHealPercent.TryGetValue(deckClass, out var healEntry) ? healEntry.Value : 15;
            int freeMoves = Plugin.ClassFreeMoves.TryGetValue(deckClass, out var moveEntry) ? moveEntry.Value : 2;

            Plugin.LogInstance?.LogInfo($"[Turn Start] Deck: {deckLabel} -> Class: {deckClass} (Heal={healPct}%, FreeMoves={freeMoves})");

            // STEP 0 (Counter Class ONLY): Gain 150% of Missing HP as Block!
            try
            {
                if (deckClass == DeckClass.Counter)
                {
                    EntityData player = board.Entities[playerIdx];
                    if (player.Valid != 0 && player.IsAlive() && player.MaxHealth > 0)
                    {
                        int missingHp = Math.Max(0, player.MaxHealth - player.Health);
                        int bonusBlock = (int)Math.Round(missingHp * Plugin.CounterMissingHpBlockRatio.Value);
                        if (bonusBlock > 0)
                        {
                            player.ModifyBlock(bonusBlock);
                            board.Entities[playerIdx] = player;
                            Plugin.LogInstance?.LogInfo($"[Counter / The Middle] Missing HP={missingHp} -> +{bonusBlock} Block (150%).");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in Counter Missing-HP Block: {ex}");
            }

            // PER-CLASS HEAL
            try
            {
                if (healPct > 0)
                {
                    EntityData player = board.Entities[playerIdx];
                    if (player.Valid != 0 && player.IsAlive() && player.MaxHealth > 0)
                    {
                        int healAmount = Math.Max(1, (int)Math.Round(player.MaxHealth * (healPct / 100.0f)));
                        int oldHp = player.Health;
                        player.ModifyHealth(healAmount, true);
                        board.Entities[playerIdx] = player;
                        Plugin.LogInstance?.LogInfo($"[{deckClass}] Healed player +{healAmount} HP ({oldHp} -> {player.Health}/{player.MaxHealth})");
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in Class Heal: {ex}");
            }

            // PER-CLASS FREE MOVEMENTS (Slip+)
            try
            {
                if (freeMoves > 0 && AbilityDataSystem.Instance != null && board.EntityAbilities != null && playerIdx < board.EntityAbilities.Length)
                {
                    string moveId = ResolveValidAbilityId("slip_upgrade", "slip");
                    int moveHash = AbilityDataSystem.Instance.GetAbilityHashedIdFromUniqueStringId(moveId);
                    if (moveHash != AbilityDataSystem.INVALID_HASH_ID)
                    {
                        var playerAbilities = board.EntityAbilities[playerIdx];
                        if (playerAbilities != null)
                        {
                            for (int i = 0; i < freeMoves; i++)
                                playerAbilities.DrawTemporaryCard(moveHash, false);
                            board.EntityAbilities[playerIdx] = playerAbilities;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in Class Free Moves: {ex}");
            }

            // CLASS-SPECIFIC PERKS (Polished v3.1.0)
            try
            {
                EntityData player = board.Entities[playerIdx];

                switch (deckClass)
                {
                    case DeckClass.Counter:
                    {
                        // The Middle (Limbus Company): Heavy Counter + Purple Aura + Vengeance Resonance
                        string counterAbility = ResolveValidAbilityId(Plugin.CounterAbilityId.Value, "heavy_strike", "front_kick_upgrade");
                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_middle_counter",
                            EntityStatusData.StatusTypeEnum.Counter,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            1, 99,
                            new EntityStatusData.Param
                            {
                                Type = EntityStatusData.StatusParamType.Ability,
                                ApplyType = EntityStatusData.ParamApplyTypeEnum.First,
                                Value = 0,
                                StringValue = counterAbility
                            });

                        int aliveMarkedCount = 0;
                        var entities = board.Entities;
                        for (int i = 0; i < entities.Length; i++)
                        {
                            if (!Plugin.MiddleMarkedEnemies.Contains(i)) continue;
                            EntityData e = entities[i];
                            if (e.Valid != 0 && e.Faction == EntityData.EntityFaction.Enemies && e.IsAlive())
                            {
                                aliveMarkedCount++;
                                e.ShouldOverrideMaterialColour = true;
                                e.MaterialOverrideColour = MiddlePurpleAura;
                                e.TintAmount = 0.6f;
                                e.UIColour = MiddlePurpleUI;
                                entities[i] = e;
                            }
                            else
                            {
                                Plugin.MiddleMarkedEnemies.Remove(i);
                            }
                        }

                        if (aliveMarkedCount > 0)
                        {
                            int resonanceDmg = aliveMarkedCount * Plugin.CounterDamagePerMarkedEnemy.Value;
                            player.DamageModifier += resonanceDmg;
                            player.ShouldOverrideMaterialColour = true;
                            player.MaterialOverrideColour = MiddlePurpleAura;
                            player.TintAmount = 0.25f;
                            board.Entities[playerIdx] = player;
                            Plugin.LogInstance?.LogInfo($"[Counter / The Middle] Vengeance Resonance: {aliveMarkedCount} marked -> +{resonanceDmg} Damage!");
                        }
                        else
                        {
                            player.ShouldOverrideMaterialColour = false;
                            player.TintAmount = 0f;
                            board.Entities[playerIdx] = player;
                        }
                        break;
                    }

                    case DeckClass.Balanced:
                    {
                        // +1 Momentum + 4 Tactical Block every turn (+ Uncounterable Auto-Attack)
                        player.Energy += 1;
                        player.ModifyBlock(4);
                        board.Entities[playerIdx] = player;
                        break;
                    }

                    case DeckClass.Aggressive:
                    {
                        // +2 Damage stacking every turn + Min Combo 2 + InvincibleFromFront + Auto-Face Enemy (+ Uncounterable Heavy Auto-Attack)
                        Plugin.AccumulatedBoardDamageBonus += 2;
                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_retain_dmg",
                            EntityStatusData.StatusTypeEnum.RetainDamageModifier,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            99, 99);

                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_aggro_mincombo",
                            EntityStatusData.StatusTypeEnum.ModifyMinCombo,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            99, 99,
                            new EntityStatusData.Param
                            {
                                Type = EntityStatusData.StatusParamType.ComboDelta,
                                ApplyType = EntityStatusData.ParamApplyTypeEnum.First,
                                Value = 2
                            });

                        player.DamageModifier = Math.Max(player.DamageModifier + 2, Plugin.AccumulatedBoardDamageBonus);
                        if (player.Combo < 2) player.Combo = 2;
                        player.InvincibleFromFront = true;
                        board.Entities[playerIdx] = player;
                        break;
                    }

                    case DeckClass.Trickster:
                    {
                        // +1 Momentum + Retain Combo + Unused Move cards -> Dodge at end of turn
                        // Bonus: If starting turn with Combo >= 2, draw +1 extra card!
                        player.Energy += 1;
                        board.Entities[playerIdx] = player;

                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_trickster_retaincombo",
                            EntityStatusData.StatusTypeEnum.RetainCombo,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            99, 99);

                        if (player.Combo >= 2 && board.EntityAbilities != null && playerIdx < board.EntityAbilities.Length)
                        {
                            var abil = board.EntityAbilities[playerIdx];
                            if (abil != null)
                            {
                                abil.DrawCardWithDiscardPileFallback(CardFilterEnum.All, null);
                                board.EntityAbilities[playerIdx] = abil;
                                Plugin.LogInstance?.LogInfo("[Trickster] High Combo Momentum -> Drew +1 bonus card!");
                            }
                        }
                        break;
                    }

                    case DeckClass.Grappler:
                    {
                        // +6 Push Damage + Push Immunity + InvincibleFromFront + Auto-Face Enemy (+ Uncounterable Front-Kick Auto-Attack)
                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_push_dmg",
                            EntityStatusData.StatusTypeEnum.ModifyPushDamage,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            1, 99,
                            new EntityStatusData.Param
                            {
                                Type = EntityStatusData.StatusParamType.DamageDelta,
                                ApplyType = EntityStatusData.ParamApplyTypeEnum.Additive,
                                Value = 6
                            });

                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_grappler_unmovable",
                            EntityStatusData.StatusTypeEnum.PushImmunity,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            1, 99);

                        player.InvincibleFromFront = true;
                        board.Entities[playerIdx] = player;
                        break;
                    }

                    case DeckClass.Slasher:
                    {
                        // Blood / Bleed Specialist: +3 Bleed on attacks + Bloodthirst + Arterial Rupture (Bleed >= 5 -> Crimson Glow & Vulnerable!)
                        int bleedAdd = Math.Max(1, Plugin.SlasherBleedOnAttack.Value);
                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_slasher_bleed",
                            EntityStatusData.StatusTypeEnum.AddsBleedingTurns,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            1, 99,
                            new EntityStatusData.Param
                            {
                                Type = EntityStatusData.StatusParamType.BleedingAmount,
                                ApplyType = EntityStatusData.ParamApplyTypeEnum.Additive,
                                Value = bleedAdd
                            });

                        int totalEnemyBleed = 0;
                        var entities = board.Entities;
                        for (int i = 0; i < entities.Length; i++)
                        {
                            EntityData e = entities[i];
                            if (e.Valid != 0 && e.Faction == EntityData.EntityFaction.Enemies && e.IsAlive() && e.Bleeding > 0)
                            {
                                totalEnemyBleed += e.Bleeding;
                                if (e.Bleeding >= 5)
                                {
                                    // Arterial Rupture: Heavily bleeding enemies glow Crimson & become Vulnerable!
                                    e.ShouldOverrideMaterialColour = true;
                                    e.MaterialOverrideColour = SlasherCrimsonAura;
                                    e.TintAmount = 0.55f;
                                    e.UIColour = SlasherCrimsonUI;
                                    entities[i] = e;

                                    ApplyStatusHelper(
                                        board, i,
                                        "easymod_slasher_rupture",
                                        EntityStatusData.StatusTypeEnum.Vulnerable,
                                        EntityStatusData.StatusConsumeTypeEnum.Turn,
                                        EntityStatusData.ApplyTypeEnum.Replace,
                                        1, 99);
                                }
                            }
                        }

                        if (totalEnemyBleed > 0)
                        {
                            int bloodDmg = Math.Max(1, totalEnemyBleed / 2);
                            player.DamageModifier += bloodDmg;
                            if (totalEnemyBleed >= 6) player.Energy += 1;
                            board.Entities[playerIdx] = player;
                        }
                        break;
                    }

                    case DeckClass.GunFu:
                    {
                        // +1 Momentum + Stacking Gun Damage + Maintain Pistol Stance + Armor-Piercing Bullets!
                        player.Energy += 1;
                        board.Entities[playerIdx] = player;

                        Plugin.AccumulatedBoardDamageBonus += 2;
                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_gun_dmg",
                            EntityStatusData.StatusTypeEnum.ModifyGunDamage,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            1, 99,
                            new EntityStatusData.Param
                            {
                                Type = EntityStatusData.StatusParamType.DamageDelta,
                                ApplyType = EntityStatusData.ParamApplyTypeEnum.Additive,
                                Value = 1 + Plugin.AccumulatedBoardDamageBonus
                            });

                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_gun_stance",
                            EntityStatusData.StatusTypeEnum.MaintainPistolStance,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            99, 99);

                        ApplyStatusHelper(
                            board, playerIdx,
                            "easymod_gun_ap",
                            EntityStatusData.StatusTypeEnum.GunDamageCausedIgnoresBlock,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            1, 99);
                        break;
                    }

                    case DeckClass.Companion:
                    {
                        // Heal Companion/K-9 by 20% + Pack Tactics (Half Damage Taken + +3 Damage for Companion!)
                        int assistIdx = board.GetPlayerAssistantEntityIndex();
                        if (assistIdx >= 0 && assistIdx < board.Entities.Length)
                        {
                            EntityData assist = board.Entities[assistIdx];
                            if (assist.Valid != 0 && assist.IsAlive() && assist.MaxHealth > 0)
                            {
                                if (healPct > 0)
                                {
                                    int healAmt = Math.Max(1, (int)Math.Round(assist.MaxHealth * (healPct / 100.0f)));
                                    assist.ModifyHealth(healAmt, true);
                                }
                                assist.DamageModifier = Math.Max(assist.DamageModifier, 3);
                                board.Entities[assistIdx] = assist;

                                ApplyStatusHelper(
                                    board, playerIdx,
                                    "easymod_pack_tough",
                                    EntityStatusData.StatusTypeEnum.AllyBuff_HalfDamageTaken,
                                    EntityStatusData.StatusConsumeTypeEnum.Turn,
                                    EntityStatusData.ApplyTypeEnum.Replace,
                                    1, 99);
                            }
                        }
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in Class Perks (SetupBoardForNewTurn): {ex}");
            }

            try
            {
                RefreshEnemyTileSnapshot(board, true);
            }
            catch { }
        }

        /// <summary>
        /// Trickster Perk: Convert every unused Move card left in hand at end of turn into Dodge!
        /// </summary>
        [HarmonyPatch(typeof(BoardSystem), nameof(BoardSystem.BeginNextPhase))]
        [HarmonyPrefix]
        public static void BoardSystem_BeginNextPhase_Prefix(BoardSystem __instance)
        {
            try
            {
                if (__instance == null || !__instance.IsPlayerTurn()) return;
                if (DetectCurrentDeckClass(out _) != DeckClass.Trickster) return;

                var board = __instance.CurrentBoard;
                if (board == null || !board.Valid || board.Entities == null || board.EntityAbilities == null) return;

                int currentTurn = board.TurnStateData != null ? board.TurnStateData.TurnCounter : 0;
                if (Plugin.LastTricksterDodgeTurn == currentTurn) return;
                Plugin.LastTricksterDodgeTurn = currentTurn;

                int playerIdx = __instance.GetPlayerEntityIndex();
                if (playerIdx < 0 || playerIdx >= board.EntityAbilities.Length) return;

                var abil = board.EntityAbilities[playerIdx];
                if (abil == null) return;

                int unusedMoveCards = abil.GetCardTypeCountInHand(CardType.Move, false);
                if (unusedMoveCards > 0)
                {
                    ApplyStatusHelper(
                        board, playerIdx,
                        "easymod_trickster_dodge",
                        EntityStatusData.StatusTypeEnum.Dodge,
                        EntityStatusData.StatusConsumeTypeEnum.Both,
                        EntityStatusData.ApplyTypeEnum.StackUses,
                        1, unusedMoveCards);

                    Plugin.LogInstance?.LogInfo($"[Trickster] End of turn with {unusedMoveCards} unused Move cards -> Granted +{unusedMoveCards} Dodge!");
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in Trickster End-Turn Dodge: {ex}");
            }
        }

        /// <summary>
        /// Handles on-hit & on-kill effects for Counter Striker (The Middle) & Slasher (Blood Siphon / Arterial Rupture).
        /// </summary>
        [HarmonyPatch(typeof(ActionSystem), nameof(ActionSystem.FinaliseActions))]
        [HarmonyPrefix]
        public static void ActionSystem_FinaliseActions_Prefix(ActionSystem __instance)
        {
            try
            {
                if (__instance == null) return;
                DeckClass deckClass = DetectCurrentDeckClass(out _);
                if (deckClass != DeckClass.Counter && deckClass != DeckClass.Slasher) return;

                var boardSystem = BoardSystem.Instance;
                if (boardSystem == null) return;

                var board = boardSystem.CurrentBoard;
                if (board == null || !board.Valid || board.Entities == null) return;

                int playerIdx = boardSystem.GetPlayerEntityIndex();
                if (playerIdx < 0 || playerIdx >= board.Entities.Length) return;

                EntityData player = board.Entities[playerIdx];
                if (player.Valid == 0) return;

                // Check if any Middle-Marked enemy was just killed -> Vengeance Fulfilled (+1 Momentum & +5 Block)!
                if (deckClass == DeckClass.Counter && Plugin.MiddleMarkedEnemies.Count > 0)
                {
                    List<int> deadMarked = null;
                    foreach (int markedIdx in Plugin.MiddleMarkedEnemies)
                    {
                        if (markedIdx < 0 || markedIdx >= board.Entities.Length || !board.Entities[markedIdx].IsAlive())
                        {
                            deadMarked ??= new List<int>();
                            deadMarked.Add(markedIdx);
                        }
                    }
                    if (deadMarked != null)
                    {
                        foreach (int idx in deadMarked)
                        {
                            Plugin.MiddleMarkedEnemies.Remove(idx);
                            player = board.Entities[playerIdx];
                            if (player.IsAlive())
                            {
                                player.Energy += 1;
                                player.ModifyBlock(5);
                                board.Entities[playerIdx] = player;
                                Plugin.LogInstance?.LogInfo($"[Counter / The Middle] Vengeance Fulfilled on Enemy #{idx}! Gained +1 Momentum & +5 Block!");
                            }
                        }
                    }
                }

                var actions = __instance.GetActions();
                if (actions == null || actions.Length == 0) return;

                HashSet<int> processedEntities = null;

                for (int i = 0; i < actions.Length; i++)
                {
                    var act = actions[i];
                    if (act == null || !act.Finished) continue;

                    var dmgAct = act.TryCast<Action_DamageTile>();
                    if (dmgAct == null) continue;

                    var data = dmgAct.currentData;
                    if (data == null || data.DamageData == null) continue;

                    int sourceIdx = data.DamageData.DamageSourceEntityIndex;

                    // COUNTER STRIKER — THE MIDDLE (VENGEANCE MARK + PURPLE VFX)
                    if (deckClass == DeckClass.Counter)
                    {
                        if (sourceIdx < 0 || sourceIdx == playerIdx || sourceIdx >= board.Entities.Length) continue;
                        bool targetedPlayer = (data.EntityIndex == playerIdx) || (data.TileIndex == player.TileIndex);
                        if (!targetedPlayer) continue;

                        EntityData attacker = board.Entities[sourceIdx];
                        if (attacker.Valid == 0 || attacker.Faction != EntityData.EntityFaction.Enemies || !attacker.IsAlive()) continue;

                        processedEntities ??= new HashSet<int>();
                        if (!processedEntities.Add(sourceIdx)) continue;

                        int extraDmg = Math.Max(1, Plugin.CounterVengeanceExtraDamageTaken.Value);
                        bool isNewlyMarked = Plugin.MiddleMarkedEnemies.Add(sourceIdx);

                        ApplyStatusHelper(
                            board, sourceIdx,
                            "easymod_middle_vuln",
                            EntityStatusData.StatusTypeEnum.Vulnerable,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            99, 99);

                        ApplyStatusHelper(
                            board, sourceIdx,
                            "easymod_middle_weaken",
                            EntityStatusData.StatusTypeEnum.Weakened,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.Replace,
                            2, 99);

                        ApplyStatusHelper(
                            board, sourceIdx,
                            "easymod_middle_vengeance",
                            EntityStatusData.StatusTypeEnum.ModifyDamageRecieved,
                            EntityStatusData.StatusConsumeTypeEnum.Turn,
                            EntityStatusData.ApplyTypeEnum.StackValue,
                            99, 99,
                            new EntityStatusData.Param
                            {
                                Type = EntityStatusData.StatusParamType.DamageRecievedDelta,
                                ApplyType = EntityStatusData.ParamApplyTypeEnum.Additive,
                                Value = extraDmg
                            });

                        attacker.ShouldOverrideMaterialColour = true;
                        attacker.MaterialOverrideColour = MiddlePurpleAura;
                        attacker.TintAmount = 0.65f;
                        attacker.UIColour = MiddlePurpleUI;
                        board.Entities[sourceIdx] = attacker;

                        try { EntityVisualsSystem.Instance?.UpdateEntity(attacker); } catch { }
                        TryPlayVisualEffectOnEntity(board, attacker, "vfx_heavy_hit", true);

                        if (isNewlyMarked)
                        {
                            player = board.Entities[playerIdx];
                            player.DamageModifier += Plugin.CounterDamagePerMarkedEnemy.Value;
                            player.ShouldOverrideMaterialColour = true;
                            player.MaterialOverrideColour = MiddlePurpleAura;
                            player.TintAmount = 0.25f;
                            board.Entities[playerIdx] = player;
                            try { EntityVisualsSystem.Instance?.UpdateEntity(player); } catch { }
                        }

                        Plugin.LogInstance?.LogInfo($"[Counter / The Middle] Enemy #{sourceIdx} marked with Book of Vengeance!");
                    }
                    // SLASHER — BLOOD SIPHON, HEMORRHAGE & ARTERIAL RUPTURE
                    else if (deckClass == DeckClass.Slasher)
                    {
                        if (sourceIdx != playerIdx) continue;

                        int targetIdx = data.EntityIndex;
                        if (targetIdx < 0 || targetIdx >= board.Entities.Length)
                        {
                            EntityData tileEnt = board.GetFirstEntityDataForTileIndex(data.TileIndex, BoardSystem.Board.EntityCheckType.IncludeDownedEntities);
                            if (tileEnt.Valid != 0) targetIdx = tileEnt.Index;
                        }

                        if (targetIdx < 0 || targetIdx == playerIdx || targetIdx >= board.Entities.Length) continue;

                        EntityData target = board.Entities[targetIdx];
                        if (target.Valid == 0 || target.Faction != EntityData.EntityFaction.Enemies || target.Bleeding <= 0) continue;

                        processedEntities ??= new HashSet<int>();
                        if (!processedEntities.Add(targetIdx)) continue;

                        int siphonHeal = Plugin.SlasherBloodSiphonHeal.Value;
                        if (siphonHeal > 0)
                        {
                            player = board.Entities[playerIdx];
                            if (player.IsAlive())
                            {
                                player.ModifyHealth(siphonHeal, true);
                                board.Entities[playerIdx] = player;
                            }
                        }

                        int bonusBleed = Plugin.SlasherBonusBleedOnBleedingTarget.Value;
                        if (bonusBleed > 0 && target.IsAlive())
                        {
                            target.ApplyBleedingDamage(bonusBleed);
                            if (target.Bleeding >= 5)
                            {
                                target.ShouldOverrideMaterialColour = true;
                                target.MaterialOverrideColour = SlasherCrimsonAura;
                                target.TintAmount = 0.55f;
                                target.UIColour = SlasherCrimsonUI;
                                ApplyStatusHelper(
                                    board, targetIdx,
                                    "easymod_slasher_rupture",
                                    EntityStatusData.StatusTypeEnum.Vulnerable,
                                    EntityStatusData.StatusConsumeTypeEnum.Turn,
                                    EntityStatusData.ApplyTypeEnum.Replace,
                                    1, 99);
                            }
                            board.Entities[targetIdx] = target;
                            try { EntityVisualsSystem.Instance?.UpdateEntity(target); } catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in FinaliseActions_Prefix: {ex}");
            }
        }

        [HarmonyPatch(typeof(AIPhaseSystem), nameof(AIPhaseSystem.CheckForSupportAttacks))]
        [HarmonyPrefix]
        public static void AIPhaseSystem_CheckForSupportAttacks_Prefix()
        {
            try
            {
                DeckClass deckClass = DetectCurrentDeckClass(out _);
                if (!ClassHasAutoAttack(deckClass, out string preferredAbilityId)) return;

                var boardSystem = BoardSystem.Instance;
                if (boardSystem == null) return;

                var board = boardSystem.CurrentBoard;
                if (board == null || !board.Valid || board.Entities == null) return;

                var actionSystem = ActionSystem.Instance;
                if (actionSystem != null && (actionSystem.IsRunningAbilityReaction || actionSystem.IsRunningSupportAttack))
                {
                    RefreshEnemyTileSnapshot(board, false);
                    return;
                }

                int playerIdx = boardSystem.GetPlayerEntityIndex();
                if (playerIdx < 0 || playerIdx >= board.Entities.Length) return;

                EntityData player = board.Entities[playerIdx];
                if (player.Valid == 0 || !player.IsAlive() || player.IsDowned() || player.IsStunned())
                {
                    RefreshEnemyTileSnapshot(board, false);
                    return;
                }

                if (board.ID != Plugin.LastTrackedBoardId)
                {
                    Plugin.LastTrackedBoardId = board.ID;
                    Plugin.AccumulatedBoardDamageBonus = 0;
                    Plugin.LastTricksterDodgeTurn = -1;
                    Plugin.MiddleMarkedEnemies.Clear();
                    Plugin.LastEnemyTileByEntityIndex.Clear();
                }

                var entities = board.Entities;
                int count = entities.Length;
                for (int i = 0; i < count; i++)
                {
                    if (i == playerIdx) continue;
                    EntityData entity = entities[i];
                    if (entity.Valid == 0 || entity.Faction != EntityData.EntityFaction.Enemies || !entity.IsAlive() || entity.IsDowned())
                    {
                        Plugin.LastEnemyTileByEntityIndex.Remove(i);
                        continue;
                    }

                    int currentTile = entity.TileIndex;
                    bool hadPrev = Plugin.LastEnemyTileByEntityIndex.TryGetValue(i, out int prevTile);
                    Plugin.LastEnemyTileByEntityIndex[i] = currentTile;

                    bool enteredRange = (!hadPrev || prevTile != currentTile) && board.AreEntitiesAdjacent(playerIdx, i);
                    if (enteredRange)
                    {
                        TriggerReactiveAttack(board, playerIdx, i, preferredAbilityId);
                    }
                }

                // Aggressive & Grappler: Keep Front Invincibility active
                if (deckClass == DeckClass.Aggressive || deckClass == DeckClass.Grappler)
                {
                    player = board.Entities[playerIdx];
                    if (!player.InvincibleFromFront)
                    {
                        player.InvincibleFromFront = true;
                        board.Entities[playerIdx] = player;
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.LogInstance?.LogError($"Error in CheckForSupportAttacks_Prefix: {ex}");
            }
        }

        private static void RefreshEnemyTileSnapshot(BoardSystem.Board board, bool clearFirst)
        {
            if (clearFirst)
                Plugin.LastEnemyTileByEntityIndex.Clear();
            if (board?.Entities == null) return;

            var entities = board.Entities;
            int len = entities.Length;
            for (int i = 0; i < len; i++)
            {
                EntityData e = entities[i];
                if (e.Valid != 0 && e.Faction == EntityData.EntityFaction.Enemies && e.IsAlive())
                {
                    Plugin.LastEnemyTileByEntityIndex[i] = e.TileIndex;
                }
            }
        }

        private static void TriggerReactiveAttack(BoardSystem.Board board, int playerIdx, int enemyIdx, string preferredAbilityId)
        {
            string abilityId = ResolveValidAbilityId(preferredAbilityId, "quick_strike");

            if (Plugin.AutoAttackNeverCountered.Value)
            {
                ApplyStatusHelper(
                    board, playerIdx,
                    "easymod_nocounter_support",
                    EntityStatusData.StatusTypeEnum.SupportAttacksCannotBeCountered,
                    EntityStatusData.StatusConsumeTypeEnum.Turn,
                    EntityStatusData.ApplyTypeEnum.Replace,
                    1, 99);
            }

            ApplyStatusHelper(
                board, playerIdx,
                "easymod_range_attack",
                EntityStatusData.StatusTypeEnum.SupportAttack,
                EntityStatusData.StatusConsumeTypeEnum.Use,
                EntityStatusData.ApplyTypeEnum.Replace,
                1, 1,
                new EntityStatusData.Param
                {
                    Type = EntityStatusData.StatusParamType.Ability,
                    ApplyType = EntityStatusData.ParamApplyTypeEnum.First,
                    Value = 0,
                    StringValue = abilityId
                });

            board.RequestSupportAttack(playerIdx, enemyIdx);
        }
    }
}
