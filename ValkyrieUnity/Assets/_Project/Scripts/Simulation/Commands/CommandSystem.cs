using System;
using System.Collections.Generic;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Units;

namespace Valkyrie.Simulation.Commands
{
    public enum StrategicFocus
    {
        FocusA = 0,
        FocusB = 1,
        SplitPush = 2
    }

    public enum SynergyPolicy
    {
        ProtectCore = 0,  // 抱团护核
        SyncBurst = 1,    // 同步集火
        AmbushPocket = 2  // 诱敌口袋
    }

    public enum TempoLevel
    {
        EmergencyRetreat = 1, // 1. 紧急撤退
        ProbeRegroup = 2,     // 2. 集结试探
        NormalSkirmish = 3,   // 3. 常规拉锯
        FullPush = 4          // 4. 全军强开
    }

    /// <summary>
    /// Resolved per-unit directive after applying GDD §5.3 three-layer command priority rules.
    /// </summary>
    public struct EffectiveDirective
    {
        public bool ForceRetreatToRepair;
        public bool IsOperatingIndependently;
        public bool IsInSynergyOverrideWindow;
        public int SynergyOverrideTargetUnitId;
        public int PreferredObjectiveNodeId;
        public float EffectiveCautionThreshold;
        public bool HoldOutsideChoke;
        public bool AllowHighCostSkills;
        public bool ForceCrossChokePush;
        public float SynergyHoldBurstPenalty;
    }

    public sealed class TeamCommandState
    {
        public TeamSide Team;
        public StrategicFocus Focus = StrategicFocus.FocusA;
        public bool AirdropPriorityActive;

        public SynergyPolicy Synergy = SynergyPolicy.ProtectCore;
        public float SynergySwitchCooldown;
        public float SynergyWindowTimer;
        public float SynergyWindowCooldown;
        public int SynergyTargetUnitId = -1;
        public int CoreAnchorUnitId = -1;

        public TempoLevel Tempo = TempoLevel.NormalSkirmish;
        public float TempoSwitchCooldown;
        public float FullPushRemainingTimer;

        public float DeploymentSlots;
        public float MaxDeploymentSlots;

        public TeamCommandState(TeamSide team, SimBalanceConfig config)
        {
            Team = team;
            MaxDeploymentSlots = config.MaxDeploymentSlots;
            DeploymentSlots = config.MaxDeploymentSlots;
        }

        public void Tick(float dt, SimBalanceConfig config)
        {
            DeploymentSlots = SimMath.Clamp(DeploymentSlots + config.DeploymentSlotRegenPerSec * dt, 0f, MaxDeploymentSlots);
            if (TempoSwitchCooldown > 0f) TempoSwitchCooldown = Math.Max(0f, TempoSwitchCooldown - dt);
            if (SynergySwitchCooldown > 0f) SynergySwitchCooldown = Math.Max(0f, SynergySwitchCooldown - dt);
            if (SynergyWindowCooldown > 0f) SynergyWindowCooldown = Math.Max(0f, SynergyWindowCooldown - dt);

            if (SynergyWindowTimer > 0f)
            {
                SynergyWindowTimer = Math.Max(0f, SynergyWindowTimer - dt);
                if (SynergyWindowTimer <= 0f)
                {
                    SynergyTargetUnitId = -1;
                }
            }

            if (Tempo == TempoLevel.FullPush && FullPushRemainingTimer > 0f)
            {
                FullPushRemainingTimer = Math.Max(0f, FullPushRemainingTimer - dt);
            }
        }

        public bool TrySetFocus(StrategicFocus newFocus)
        {
            if (Focus == newFocus && !AirdropPriorityActive) return false;
            Focus = newFocus;
            AirdropPriorityActive = false;
            return true;
        }

        public bool TrySetAirdropPriority(bool active, bool isAirdropWarningOrAvailable)
        {
            if (active && !isAirdropWarningOrAvailable) return false;
            AirdropPriorityActive = active;
            return true;
        }

        public bool TrySetSynergy(SynergyPolicy newSynergy, SimBalanceConfig config)
        {
            if (Synergy == newSynergy) return false;

            // High-frequency switching consumes a shared tactical deployment slot (GDD §5.1.5)
            if (SynergySwitchCooldown > 0f)
            {
                if (DeploymentSlots < config.SynergySwitchSlotCost) return false;
                DeploymentSlots -= config.SynergySwitchSlotCost;
            }

            Synergy = newSynergy;
            SynergySwitchCooldown = config.SynergySwitchFreeCooldown;
            SynergyWindowTimer = 0f;
            SynergyTargetUnitId = -1;
            return true;
        }

        public bool TrySetTempo(TempoLevel newTempo, SimBalanceConfig config, IReadOnlyList<UnitState> teamUnits)
        {
            if (Tempo == newTempo) return false;

            bool isExtreme = newTempo == TempoLevel.EmergencyRetreat || newTempo == TempoLevel.FullPush;
            if (isExtreme)
            {
                if (DeploymentSlots < config.ExtremeTempoSlotCost) return false;
                DeploymentSlots -= config.ExtremeTempoSlotCost;
            }
            else
            {
                if (TempoSwitchCooldown > 0f) return false;
                TempoSwitchCooldown = config.GentleTempoSwitchCooldown;
            }

            Tempo = newTempo;

            // Reset per-unit rearguard override whenever leaving/entering retreat
            for (int i = 0; i < teamUnits.Count; i++)
            {
                if (teamUnits[i].Team == Team)
                {
                    teamUnits[i].HoldRearguardOverride = false;
                }
            }

            if (newTempo == TempoLevel.FullPush)
            {
                FullPushRemainingTimer = config.FullPushDurationSeconds;
            }
            else
            {
                FullPushRemainingTimer = 0f;
            }

            return true;
        }

        public void ForceAutoRevertTempo(TempoLevel targetTempo, IReadOnlyList<UnitState> teamUnits)
        {
            Tempo = targetTempo;
            FullPushRemainingTimer = 0f;
            for (int i = 0; i < teamUnits.Count; i++)
            {
                if (teamUnits[i].Team == Team)
                {
                    teamUnits[i].HoldRearguardOverride = false;
                }
            }
        }

        public bool TrySetUnitStance(UnitState unit, StanceSlot newStance, SimBalanceConfig config)
        {
            if (unit == null || unit.Team != Team) return false;
            if (unit.ActiveStance == newStance) return false;
            if (unit.StanceSwitchCooldown > 0f) return false;

            unit.ActiveStance = newStance;
            unit.StanceSwitchCooldown = config.UnitStanceSwitchCooldown;
            return true;
        }

        public bool ToggleRearguardDuringRetreat(UnitState unit)
        {
            if (unit == null || unit.Team != Team || Tempo != TempoLevel.EmergencyRetreat) return false;
            unit.HoldRearguardOverride = !unit.HoldRearguardOverride;
            return true;
        }

        public void TriggerSynergyWindow(int targetUnitId, SimBalanceConfig config)
        {
            SynergyWindowTimer = config.SynergyWindowDurationSeconds;
            SynergyWindowCooldown = config.SynergyWindowInternalCooldown;
            SynergyTargetUnitId = targetUnitId;
        }
    }

    /// <summary>
    /// Enforces GDD §5.3 three-layer command priority & anti-conflict rules.
    /// </summary>
    public static class CommandPriorityResolver
    {
        public static EffectiveDirective Resolve(
            UnitState unit,
            TeamCommandState cmd,
            TacticalGraph graph,
            SimBalanceConfig config,
            bool airdropActive)
        {
            var stance = unit.GetActiveStanceSpec();
            var d = new EffectiveDirective();

            // Compute dynamic caution threshold (GDD §3.1)
            float caution = config.DefaultCautionThreshold + stance.CautionOffset;
            switch (cmd.Tempo)
            {
                case TempoLevel.EmergencyRetreat:
                    caution += 30f;
                    break;
                case TempoLevel.ProbeRegroup:
                    caution += 15f;
                    break;
                case TempoLevel.FullPush:
                    caution -= 18f;
                    break;
            }
            switch (unit.Personality)
            {
                case PersonalityTag.Aggressive:
                    caution -= 6f;
                    break;
                case PersonalityTag.Cautious:
                    caution += 8f;
                    break;
            }
            d.EffectiveCautionThreshold = SimMath.Clamp(caution, 8f, 80f);

            // Priority 1: Emergency Retreat overrides everything unless manually set to rearguard
            if (cmd.Tempo == TempoLevel.EmergencyRetreat && !unit.HoldRearguardOverride)
            {
                var repairNode = graph.FindNodeByType(NodeType.RepairStation, unit.Team);
                d.ForceRetreatToRepair = true;
                d.PreferredObjectiveNodeId = repairNode != null ? repairNode.NodeId : unit.CurrentNodeId;
                d.AllowHighCostSkills = unit.Spec.Direction == DesignDirection.Commander; // Allow retreat-covering barriers/smoke
                return d;
            }

            // Priority 2: Detached special stances beat FocusA/B and ProbeRegroup
            bool detached = stance.IsDetached;
            d.IsOperatingIndependently = detached;

            // Priority 3: Synergy window temporarily overrides non-detached units for 3-6s
            if (!detached && cmd.SynergyWindowTimer > 0f && cmd.SynergyTargetUnitId >= 0)
            {
                d.IsInSynergyOverrideWindow = true;
                d.SynergyOverrideTargetUnitId = cmd.SynergyTargetUnitId;
            }

            // Objective node resolution
            if (cmd.AirdropPriorityActive && airdropActive)
            {
                var dropNode = graph.FindNodeByType(NodeType.AirdropZone);
                d.PreferredObjectiveNodeId = dropNode != null ? dropNode.NodeId : GreyboxSector01MapFactory.NodeAirdropCenter;
            }
            else if (detached && stance.AirdropBias > 20f && airdropActive)
            {
                d.PreferredObjectiveNodeId = GreyboxSector01MapFactory.NodeAirdropCenter;
            }
            else if (detached && stance.FlankBacklineBias > 20f)
            {
                // Pick opposite flank of team focus for cross-pressure
                d.PreferredObjectiveNodeId = cmd.Focus == StrategicFocus.FocusA
                    ? GreyboxSector01MapFactory.NodeFlankEast
                    : GreyboxSector01MapFactory.NodeFlankWest;
            }
            else
            {
                switch (cmd.Focus)
                {
                    case StrategicFocus.FocusA:
                        d.PreferredObjectiveNodeId = GreyboxSector01MapFactory.NodeCaptureA;
                        break;
                    case StrategicFocus.FocusB:
                        d.PreferredObjectiveNodeId = GreyboxSector01MapFactory.NodeCaptureB;
                        break;
                    case StrategicFocus.SplitPush:
                        // Even squad indices pressure A, odd indices pressure B (with mobility bias)
                        d.PreferredObjectiveNodeId = (unit.SquadIndex % 2 == 0)
                            ? GreyboxSector01MapFactory.NodeCaptureA
                            : GreyboxSector01MapFactory.NodeCaptureB;
                        break;
                }
            }

            // Tempo behavior flags
            if (!detached && cmd.Tempo == TempoLevel.ProbeRegroup)
            {
                d.HoldOutsideChoke = true;
                d.AllowHighCostSkills = false;
            }
            else if (cmd.Tempo == TempoLevel.FullPush)
            {
                d.ForceCrossChokePush = true;
                d.AllowHighCostSkills = true;
            }
            else
            {
                d.AllowHighCostSkills = unit.EnergyPercent >= d.EffectiveCautionThreshold || unit.OverdriveTimer > 0f;
            }

            // SyncBurst reserves burst slightly before window opens (GDD §5.1.2)
            if (cmd.Synergy == SynergyPolicy.SyncBurst && !d.IsInSynergyOverrideWindow && cmd.Tempo != TempoLevel.FullPush)
            {
                d.SynergyHoldBurstPenalty = 16f;
            }

            return d;
        }
    }
}
