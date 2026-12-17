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

        // D-006: Playbook, grouping, marking, priority target & cost multiplier
        public GroupRole AssignedGroupRole;
        public int MarkedEnemyUnitId;
        public int PriorityFocusUnitId;
        public bool HoldFireForAmbush;
        public bool IsPlaybookSpringActive;
        public float SkillEnergyCostMultiplier;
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

        // D-006: Tactical Card hand & active team buffs
        public readonly List<TacticalCardInstance> CardHand = new List<TacticalCardInstance>(4);
        private int _nextCardInstanceId = 1;
        public float TeamOverloadTimer;
        public float TeamHasteTimer;
        public bool HasTeamOverload => TeamOverloadTimer > 0f;
        public bool HasTeamHaste => TeamHasteTimer > 0f;

        // D-006: Pre-match & Tactical Pause playbook / formation / group / marking config
        public MainTactic MainTactic = MainTactic.BalancedSkirmish;
        public FormationPreset Formation = FormationPreset.Balanced;
        public GroupRole GroupARole = GroupRole.FrontlinePressure;
        public GroupRole GroupBRole = GroupRole.FrontlinePressure;
        public int PriorityTargetUnitId = -1;
        public readonly int[] MarkingTargets = { -1, -1, -1, -1, -1 };

        // Mirrored live state from SquadPlaybookDirector (read by UtilityBrain & HUD)
        public int ActivePlaybookPhase;
        public int PlaybookKillZoneNodeId = -1;
        public int PlaybookBaitNodeId = -1;
        public int PlaybookTargetUnitId = -1;
        public float PlaybookPhaseTimer;
        public bool PlaybookResetRequested;
        public string PlaybookStatusLabel = "常规拉锯";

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

            if (TeamOverloadTimer > 0f) TeamOverloadTimer = Math.Max(0f, TeamOverloadTimer - dt);
            if (TeamHasteTimer > 0f) TeamHasteTimer = Math.Max(0f, TeamHasteTimer - dt);
        }

        public bool TryAddCard(TacticalCardType type, int maxHand, out TacticalCardInstance added)
        {
            added = default;
            if (type == TacticalCardType.None || CardHand.Count >= maxHand) return false;
            added = new TacticalCardInstance
            {
                InstanceId = _nextCardInstanceId++,
                Type = type
            };
            CardHand.Add(added);
            return true;
        }

        public bool TryRemoveCard(int instanceId, out TacticalCardInstance removed)
        {
            removed = default;
            for (int i = 0; i < CardHand.Count; i++)
            {
                if (CardHand[i].InstanceId == instanceId)
                {
                    removed = CardHand[i];
                    CardHand.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public void SetMainTactic(MainTactic tactic)
        {
            if (MainTactic == tactic) return;
            MainTactic = tactic;
            PlaybookResetRequested = true;
            Synergy = tactic == MainTactic.LureAndAmbush
                ? SynergyPolicy.AmbushPocket
                : tactic == MainTactic.FocusedAssassination
                    ? SynergyPolicy.SyncBurst
                    : SynergyPolicy.ProtectCore;
            SynergyWindowTimer = 0f;
            SynergyTargetUnitId = -1;
        }

        public void SetPriorityTarget(int enemyUnitId)
        {
            PriorityTargetUnitId = enemyUnitId;
        }

        public void SetMarkingTarget(int squadIndex, int enemyUnitId)
        {
            if (squadIndex < 0 || squadIndex >= MarkingTargets.Length) return;
            MarkingTargets[squadIndex] = enemyUnitId;
        }

        public int GetMarkingTarget(int squadIndex)
        {
            if (squadIndex < 0 || squadIndex >= MarkingTargets.Length) return -1;
            return MarkingTargets[squadIndex];
        }

        public GroupRole GetGroupRole(int groupId) => groupId == 1 ? GroupBRole : GroupARole;

        public void SetGroupRole(int groupId, GroupRole role)
        {
            if (groupId == 1) GroupBRole = role;
            else GroupARole = role;
        }

        public void ApplyFormationPreset(FormationPreset preset, IReadOnlyList<UnitState> allUnits)
        {
            Formation = preset;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.Team != Team) continue;

                switch (preset)
                {
                    case FormationPreset.Spearhead:
                        u.FormationRow = u.Spec.Direction == DesignDirection.Assault
                            ? FormationRow.Front
                            : (u.Spec.Direction == DesignDirection.Bastion || u.Spec.Direction == DesignDirection.Skirmisher)
                                ? FormationRow.Mid
                                : FormationRow.Back;
                        u.TacticalGroupId = (u.Spec.Direction == DesignDirection.Skirmisher || u.Spec.Direction == DesignDirection.Assault) ? 1 : 0;
                        break;

                    case FormationPreset.BastionWall:
                        u.FormationRow = (u.Spec.Direction == DesignDirection.Bastion || u.Spec.Direction == DesignDirection.Assault)
                            ? FormationRow.Front
                            : u.Spec.Direction == DesignDirection.Commander
                                ? FormationRow.Mid
                                : FormationRow.Back;
                        u.TacticalGroupId = u.Spec.Direction == DesignDirection.Skirmisher ? 1 : 0;
                        break;

                    case FormationPreset.CrescentPocket:
                        u.FormationRow = (u.Spec.Direction == DesignDirection.Skirmisher || u.Spec.Direction == DesignDirection.Bastion)
                            ? FormationRow.Front
                            : u.Spec.Direction == DesignDirection.Assault
                                ? FormationRow.Mid
                                : FormationRow.Back;
                        u.TacticalGroupId = u.Spec.Direction == DesignDirection.Skirmisher ? 1 : 0;
                        break;

                    default: // Balanced 3+2
                        u.FormationRow = (u.Spec.Direction == DesignDirection.Bastion || u.Spec.Direction == DesignDirection.Assault)
                            ? FormationRow.Front
                            : u.Spec.Direction == DesignDirection.Commander
                                ? FormationRow.Mid
                                : FormationRow.Back;
                        u.TacticalGroupId = (u.Spec.Direction == DesignDirection.Skirmisher || u.Spec.Direction == DesignDirection.Support) ? 1 : 0;
                        break;
                }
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
            bool airdropActive,
            int activeAirdropNodeId = -1)
        {
            var stance = unit.GetActiveStanceSpec();
            var d = new EffectiveDirective
            {
                AssignedGroupRole = cmd.GetGroupRole(unit.TacticalGroupId),
                MarkedEnemyUnitId = cmd.GetMarkingTarget(unit.SquadIndex),
                PriorityFocusUnitId = cmd.PriorityTargetUnitId,
                HoldFireForAmbush = unit.SuppressFireForAmbush,
                SkillEnergyCostMultiplier = 1f
            };

            if (unit.IsInspired) d.SkillEnergyCostMultiplier *= config.InspireSkillEnergyCostMultiplier;
            if (cmd.HasTeamOverload) d.SkillEnergyCostMultiplier *= config.TeamOverloadSkillCostMultiplier;

            // Compute dynamic caution threshold (GDD §3.1 + D-006 formation/inspire)
            float caution = config.DefaultCautionThreshold + stance.CautionOffset;
            if (unit.FormationRow == FormationRow.Front) caution -= 4f;
            else if (unit.FormationRow == FormationRow.Back) caution += 4f;
            if (unit.IsInspired) caution += config.InspireCautionOffset;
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

            int dropNodeId = activeAirdropNodeId >= 0 ? activeAirdropNodeId : GreyboxSector01MapFactory.NodeAirdropCenter;

            // Priority 3: Synergy window / Playbook Spring temporarily overrides non-detached units for 3-6s
            bool isPlaybookSpring = cmd.ActivePlaybookPhase == 3;
            d.IsPlaybookSpringActive = isPlaybookSpring && !detached;
            if (!detached && ((cmd.SynergyWindowTimer > 0f && cmd.SynergyTargetUnitId >= 0) || (isPlaybookSpring && cmd.PlaybookTargetUnitId >= 0)))
            {
                d.IsInSynergyOverrideWindow = true;
                d.SynergyOverrideTargetUnitId = (isPlaybookSpring && cmd.PlaybookTargetUnitId >= 0)
                    ? cmd.PlaybookTargetUnitId
                    : cmd.SynergyTargetUnitId;
            }

            // Objective node resolution
            if (cmd.AirdropPriorityActive && airdropActive)
            {
                d.PreferredObjectiveNodeId = dropNodeId;
            }
            else if (detached && stance.AirdropBias > 20f && airdropActive)
            {
                d.PreferredObjectiveNodeId = dropNodeId;
            }
            else if (detached && stance.FlankBacklineBias > 20f)
            {
                // Pick opposite flank of team focus for cross-pressure
                d.PreferredObjectiveNodeId = cmd.Focus == StrategicFocus.FocusA
                    ? GreyboxSector01MapFactory.NodeFlankEast
                    : GreyboxSector01MapFactory.NodeFlankWest;
            }
            else if (!detached && cmd.MainTactic == MainTactic.LureAndAmbush && unit.ActivePlaybookRole == PlaybookRole.Bait
                     && (cmd.ActivePlaybookPhase == 1 || cmd.ActivePlaybookPhase == 2))
            {
                d.PreferredObjectiveNodeId = cmd.ActivePlaybookPhase == 1 && cmd.PlaybookBaitNodeId >= 0
                    ? cmd.PlaybookBaitNodeId
                    : cmd.PlaybookKillZoneNodeId >= 0 ? cmd.PlaybookKillZoneNodeId : GreyboxSector01MapFactory.NodeCaptureA;
            }
            else if (!detached && isPlaybookSpring && cmd.PlaybookKillZoneNodeId >= 0)
            {
                d.PreferredObjectiveNodeId = cmd.PlaybookKillZoneNodeId;
            }
            else if (!detached && d.AssignedGroupRole == GroupRole.ObjectiveRoam && cmd.Tempo != TempoLevel.ProbeRegroup)
            {
                if (airdropActive) d.PreferredObjectiveNodeId = dropNodeId;
                else d.PreferredObjectiveNodeId = cmd.Focus == StrategicFocus.FocusA
                    ? GreyboxSector01MapFactory.NodeCaptureB
                    : GreyboxSector01MapFactory.NodeCaptureA;
            }
            else if (!detached && d.AssignedGroupRole == GroupRole.FlankAmbush && cmd.Tempo != TempoLevel.ProbeRegroup
                     && cmd.Focus != StrategicFocus.SplitPush)
            {
                if (unit.Spec.OptimalRange >= 30f && unit.Spec.CanLeapHighGround)
                {
                    d.PreferredObjectiveNodeId = cmd.Focus == StrategicFocus.FocusA
                        ? GreyboxSector01MapFactory.NodeHighGroundA
                        : GreyboxSector01MapFactory.NodeHighGroundB;
                }
                else
                {
                    d.PreferredObjectiveNodeId = cmd.Focus == StrategicFocus.FocusA
                        ? GreyboxSector01MapFactory.NodeFlankWest
                        : GreyboxSector01MapFactory.NodeFlankEast;
                }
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
                        // Group B pressures B, Group A pressures A when using 2 groups; fallback to parity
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
            else if (cmd.Tempo == TempoLevel.FullPush || d.IsPlaybookSpringActive)
            {
                d.ForceCrossChokePush = true;
                d.AllowHighCostSkills = true;
            }
            else
            {
                d.AllowHighCostSkills = unit.EnergyPercent >= d.EffectiveCautionThreshold
                    || unit.OverdriveTimer > 0f
                    || unit.IsInspired
                    || cmd.HasTeamOverload;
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
