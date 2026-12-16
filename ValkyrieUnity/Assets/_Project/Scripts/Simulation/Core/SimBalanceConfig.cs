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

        // Match & Sector rules (GDD §2.1 & §8.1)
        public int AttackerStartingTickets = 24;
        public int TicketLossPerAttackerEjection = 1;
        public float MatchDurationSeconds = 300f;
        public float AttackerRespawnSeconds = 8f;
        public float DefenderRespawnSeconds = 11f;
        public float CaptureRatePerUnit = 4.5f;      // % per second (~22s solo cap, ~11s 2-unit cap; 3-5 min match pacing)
        public float CaptureDecayRate = 2.0f;

        // Single Energy Bar rules (GDD §3.1 & D-004)
        public float MaxEnergy = 100f;
        public float DefaultCautionThreshold = 36f;  // Raised slightly so units disengage before lethal burst
        public float RetreatResumeEnergyTarget = 72f;
        public float RepairStationEnergyPerSec = 26f;
        public float SprintBoostEnergyPerSec = 1.6f;
        public float PassiveOutOfCombatRegen = 1.8f;

        // Evasion & Retreat survivability (D-004)
        public float JetDodgeCooldown = 3.2f;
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

        // Airdrop rules (GDD §3.2)
        public float FirstAirdropTime = 24f;
        public float AirdropInterval = 44f;
        public float AirdropWarningDuration = 10f;
        public float AirdropExpireDuration = 28f;
        public float AirdropBatteryEnergyRestore = 45f;
        public float AirdropOverdriveDuration = 6f;
        public float AirdropEmpEnergyDrain = 20f;
        public float AirdropEmpSilenceDuration = 3.5f;
        public float AirdropDroneDuration = 12f;

        // Spatial combat formula & AI hysteresis (GDD §6.1 - §6.2 & D-004)
        public float GlobalDamageScale = 1.0f;
        public float RangedDamageScale = 0.72f;      // Keep ranged TTK healthy so melee & tactics shine
        public float MeleeDamageScale = 1.05f;       // Reward closing into melee range
        public float HighGroundDamageBonus = 1.16f;
        public float LowToHighDamagePenalty = 0.88f;
        public float RearFlankDamageBonus = 1.24f;
        public float ActionStickinessBonus = 7f;     // Reduced so survival/evasion reacts snappily
        public float AggressiveChaseChance = 0.25f;
    }
}
