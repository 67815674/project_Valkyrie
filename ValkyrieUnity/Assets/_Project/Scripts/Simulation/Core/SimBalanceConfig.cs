namespace Valkyrie.Simulation.Core
{
    /// <summary>
    /// Centralized tunable balance parameters corresponding to GDD §8.2 & Decision D-004.
    /// Tuned so teamfights last ~15-30s, melee gap-closing is rewarding, and low-energy units can evade & safely retreat.
    /// </summary>
    public sealed class SimBalanceConfig
    {
        // Simulation timing (D-004: faster 0.35s reactive AI decision cycle + instant threat interrupts)
        public float FixedStepSeconds = 0.05f;
        public float AiDecisionInterval = 0.35f;

        // Match & Sector rules (GDD §2.1 & §8.1, scaled to 5v5 per D-005)
        public int AttackerStartingTickets = 30;
        public int TicketLossPerAttackerEjection = 1;
        public float MatchDurationSeconds = 300f;
        public float AttackerRespawnSeconds = 7.5f;
        public float DefenderRespawnSeconds = 17.5f;
        public float CaptureRatePerUnit = 6.2f;      // % per second (scaled by diminishing-return stack factor)
        public float CaptureDecayRate = 0.6f;        // % per second decay toward owner when unoccupied

        // Single Energy Bar rules (GDD §3.1 & D-004)
        public float MaxEnergy = 100f;
        public float DefaultCautionThreshold = 36f;  // Raised slightly so units disengage before lethal burst
        public float RetreatResumeEnergyTarget = 72f;
        public float RepairStationEnergyPerSec = 26f;
        public float SprintBoostEnergyPerSec = 1.6f;
        public float PassiveOutOfCombatRegen = 1.8f;

        // Evasion & Retreat survivability (D-004 & D-005)
        public float JetDodgeCooldown = 4.2f;
        public float JetDodgeDuration = 0.65f;
        public float JetDodgeEvasionBonus = 0.58f;   // Active thruster sidestep cuts incoming ranged hits sharply
        public float JetDodgeEnergyCost = 2.0f;
        public float RetreatSpeedMultiplier = 1.38f; // Thruster disengage speed boost
        public float RetreatEvasionBonus = 0.28f;    // Evasive juking while retreating to repair

        // Global command & deployment slot rules (GDD §5.1)
        public float MaxDeploymentSlots = 3f;
        public float DeploymentSlotRegenPerSec = 1f / 12f;
        public float GentleTempoSwitchCooldown = 4f;
        public float ExtremeTempoSlotCost = 1f;
        public float SynergySwitchFreeCooldown = 14f;
        public float SynergySwitchSlotCost = 1f;
        public float FullPushDurationSeconds = 18f;
        public float RetreatRecoveryEnergyTarget = 62f;
        public float SynergyWindowDurationSeconds = 4.5f;
        public float SynergyWindowInternalCooldown = 12f;
        public float UnitStanceSwitchCooldown = 7f;

        // Airdrop rules (GDD §3.2 & D-006: spawns tactical cards or team buffs)
        public float FirstAirdropTime = 18f;
        public float AirdropInterval = 36f;
        public float AirdropWarningDuration = 8f;
        public float AirdropExpireDuration = 28f;
        public float AirdropCardChance = 0.65f;      // Remaining probability triggers instant team buff
        public float AirdropBatteryEnergyRestore = 45f;
        public float AirdropOverdriveDuration = 6f;
        public float AirdropEmpEnergyDrain = 20f;
        public float AirdropEmpSilenceDuration = 3.5f;
        public float AirdropDroneDuration = 12f;

        // Tactical Card & Team Buff rules (D-006)
        public int MaxCardHandSize = 4;
        public int MinStarterCards = 1;
        public int MaxStarterCards = 2;
        public float CardBarrierHp = 70f;
        public float CardBarrierDuration = 12f;
        public float CardEmpRadius = 13.5f;
        public float CardEmpEnergyDrain = 18f;
        public float CardEmpSilenceDuration = 3.5f;
        public float CardEmpArmorBreakDuration = 4.0f;
        public float CardSmokeDuration = 7.0f;
        public float CardBatteryEnergyRestore = 40f;
        public float CardBatteryShield = 18f;
        public float CardBatteryEmotionBonus = 20f;
        public float CardOverflowEnergyBonus = 12f;
        public float CardOverflowEmotionBonus = 18f;
        public float TeamOverloadDuration = 8.0f;
        public float TeamOverloadDamageMultiplier = 1.18f;
        public float TeamOverloadSkillCostMultiplier = 0.40f;
        public float TeamHasteDuration = 10.0f;
        public float TeamHasteSpeedMultiplier = 1.24f;
        public float TeamHasteEmotionGainMultiplier = 1.45f;

        // Emotion gauge & single-button Inspire rules (D-006)
        public float MaxEmotion = 100f;
        public float EmotionCombatGainPerSec = 3.8f;
        public float EmotionHitDealtGain = 1.3f;
        public float EmotionDamageTakenPer10 = 1.2f;
        public float EmotionSkillCastGain = 2.5f;
        public float EmotionEjectionBonus = 12f;
        public float EmotionAirdropBonus = 10f;
        public float EmotionStagnantGraceSeconds = 3.5f;
        public float EmotionDecayPerSec = 3.2f;
        public float InspireDurationSeconds = 5.5f;
        public float InspireDamageMultiplier = 1.24f;
        public float InspireSpeedMultiplier = 1.22f;
        public float InspireAttackIntervalMultiplier = 0.84f;
        public float InspireSkillEnergyCostMultiplier = 0.35f;
        public float InspireCautionOffset = -10f;
        public float InspireTankShield = 26f;
        public float InspireEmergencyShield = 20f;
        public float InspireCommanderShield = 14f;
        public float InspireDpsOverdriveSeconds = 2.2f;
        public float ShieldDefaultDuration = 5.0f;

        // Crossfire / Outnumber & Playbook Director rules (D-006)
        public float Crossfire2DamageMultiplier = 1.16f;
        public float Crossfire2EvasionScale = 0.72f;
        public float Crossfire3DamageMultiplier = 1.32f;
        public float Crossfire3EvasionScale = 0.50f;
        public float AmbushExposedDuration = 4.5f;
        public float AmbushExposedDamageMultiplier = 1.25f;
        public float AmbushSetupTimeout = 10.0f;
        public float AmbushPullTimeout = 10.0f;
        public float AmbushSpringDuration = 5.5f;
        public float AmbushCooldown = 8.0f;
        public float AmbushFallbackPushDuration = 6.0f;
        public float AmbushBaitRetreatEnergyPct = 45f;
        public float FocusKillWindowDuration = 4.5f;
        public float FocusKillCooldown = 7.5f;

        // Spatial combat formula & AI hysteresis (GDD §6.1 - §6.2, D-004 & D-005)
        public float GlobalDamageScale = 1.0f;
        public float RangedDamageScale = 0.86f;      // Empower Bastion choke suppression & Support anti-armor sniping
        public float MeleeDamageScale = 0.92f;       // Keep melee threatening without doubling ranged DPS
        public float MovingFirePenaltyForHeavy = 0.80f;
        public float ProtectCoreMitigationScale = 0.90f;
        public float HighGroundDamageBonus = 1.16f;
        public float LowToHighDamagePenalty = 0.88f;
        public float RearFlankDamageBonus = 1.24f;
        public float ActionStickinessBonus = 7f;     // Reduced so survival/evasion reacts snappily
        public float AggressiveChaseChance = 0.25f;
    }
}
