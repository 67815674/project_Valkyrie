using System;
using System.Collections.Generic;
using Valkyrie.Simulation.AI;
using Valkyrie.Simulation.Combat;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Units;

namespace Valkyrie.Simulation.Match
{
    public sealed class CapturePointState
    {
        public string Label;
        public int NodeId;
        public TeamSide Owner = TeamSide.Defender;
        /// <summary>0 = Full Defender control, 100 = Full Attacker control.</summary>
        public float AttackerProgress;
        public int AttackersPresent;
        public int DefendersPresent;
        public bool IsContested => AttackersPresent > 0 && DefendersPresent > 0;
    }

    public sealed class SimWorld
    {
        public readonly SimBalanceConfig Config;
        public readonly TacticalGraph Graph;
        public readonly DeterministicRng Rng;
        public readonly SimEventBus Events = new SimEventBus();
        public readonly AirdropSystem Airdrop;

        public readonly List<UnitState> Units = new List<UnitState>(8);
        public readonly TeamCommandState AttackerCommands;
        public readonly TeamCommandState DefenderCommands;
        public readonly CapturePointState PointA;
        public readonly CapturePointState PointB;

        private readonly OpponentCoachAI _defenderCoach = new OpponentCoachAI();
        private readonly OpponentCoachAI _attackerCoach = new OpponentCoachAI();

        public bool EnableDefenderCoachAI = true;
        public bool EnableAttackerCoachAI = false;

        public float MatchTime { get; private set; }
        public int AttackerTickets { get; private set; }
        public bool IsMatchOver { get; private set; }
        public TeamSide Winner { get; private set; } = TeamSide.Neutral;
        public string EndReason { get; private set; } = string.Empty;
        public bool RecommendFastForward { get; private set; }

        private float _aiTimer;
        private float _threatDecayWindowTimer;
        private int _nextUnitId = 1;

        public SimWorld(
            SimBalanceConfig config = null,
            UnitSpec[] attackerSquad = null,
            UnitSpec[] defenderSquad = null,
            int seed = 20261215)
        {
            Config = config ?? new SimBalanceConfig();
            Graph = GreyboxSector01MapFactory.Create();
            Rng = new DeterministicRng(seed);
            Airdrop = new AirdropSystem(Config);

            AttackerCommands = new TeamCommandState(TeamSide.Attacker, Config);
            DefenderCommands = new TeamCommandState(TeamSide.Defender, Config);
            DefenderCommands.Synergy = SynergyPolicy.ProtectCore;
            DefenderCommands.Focus = StrategicFocus.SplitPush;

            PointA = new CapturePointState { Label = "A", NodeId = GreyboxSector01MapFactory.NodeCaptureA, Owner = TeamSide.Defender, AttackerProgress = 0f };
            PointB = new CapturePointState { Label = "B", NodeId = GreyboxSector01MapFactory.NodeCaptureB, Owner = TeamSide.Defender, AttackerProgress = 0f };

            AttackerTickets = Config.AttackerStartingTickets;

            var atkSpecs = attackerSquad ?? PrototypeRosterFactory.DefaultAttackerSquad();
            var defSpecs = defenderSquad ?? PrototypeRosterFactory.DefaultDefenderSquad();

            SpawnTeam(TeamSide.Attacker, atkSpecs, GreyboxSector01MapFactory.NodeAttackerRepair);
            SpawnTeam(TeamSide.Defender, defSpecs, GreyboxSector01MapFactory.NodeDefenderRepair);

            RunAiDecisionPass();
        }

        public TeamCommandState GetCommands(TeamSide team) => team == TeamSide.Attacker ? AttackerCommands : DefenderCommands;

        public UnitState GetUnit(int unitId)
        {
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].UnitId == unitId) return Units[i];
            }
            return null;
        }

        public void GetTeamUnits(TeamSide team, List<UnitState> output)
        {
            output.Clear();
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].Team == team) output.Add(Units[i]);
            }
        }

        private void SpawnTeam(TeamSide team, UnitSpec[] specs, int spawnNodeId)
        {
            var threatDir = team == TeamSide.Attacker ? new SimVec3(0f, 0f, 1f) : new SimVec3(0f, 0f, -1f);
            for (int i = 0; i < specs.Length; i++)
            {
                var spec = specs[i];
                var unit = new UnitState
                {
                    UnitId = _nextUnitId++,
                    SquadIndex = i,
                    Team = team,
                    Spec = spec,
                    Personality = spec.DefaultPersonality,
                    MaxEnergy = Config.MaxEnergy,
                    Energy = Config.MaxEnergy,
                    EffectiveCautionThreshold = Config.DefaultCautionThreshold,
                    IsAlive = true,
                    CurrentNodeId = spawnNodeId,
                    DestinationNodeId = spawnNodeId,
                    NextStepNodeId = spawnNodeId,
                    Forward = threatDir,
                    StrafePhase = i * 1.7f,
                    SkillCooldowns = new float[spec.Skills.Length]
                };

                var slot = Graph.ReserveSlot(spawnNodeId, unit.UnitId, threatDir);
                if (slot != null)
                {
                    unit.AssignedSlotId = slot.SlotId;
                    unit.Position = slot.Position;
                }
                else
                {
                    var node = Graph.GetNode(spawnNodeId);
                    unit.Position = node != null ? node.Position : SimVec3.Zero;
                }

                Units.Add(unit);
            }
        }

        public void Tick(float dt)
        {
            if (IsMatchOver || dt <= 0f) return;

            MatchTime += dt;

            // 1. Update command cooldowns & shared deployment slots
            AttackerCommands.Tick(dt, Config);
            DefenderCommands.Tick(dt, Config);

            if (EnableDefenderCoachAI)
                _defenderCoach.Tick(dt, DefenderCommands, Units, Airdrop.State, PointA.AttackerProgress, PointB.AttackerProgress, Config);
            if (EnableAttackerCoachAI)
                _attackerCoach.Tick(dt, AttackerCommands, Units, Airdrop.State, PointA.AttackerProgress, PointB.AttackerProgress, Config);

            // 2. Update Core Anchor & Synergy Windows
            UpdateSynergyAnchorsAndWindows(AttackerCommands);
            UpdateSynergyAnchorsAndWindows(DefenderCommands);

            // 3. Update active Commander Barriers
            UpdateBarriers(dt);

            // 4. Update Airdrop lifecycle
            Airdrop.Tick(dt, MatchTime, Graph, Units, Config, Rng, Events, () =>
            {
                AttackerCommands.AirdropPriorityActive = false;
                DefenderCommands.AirdropPriorityActive = false;
            });

            // 5. Update Units (respawn, timers, movement, melee, dodge, repair, attacks)
            UpdateUnits(dt);

            // 6. Reactive threat interrupts (D-004: immediate rethink on sudden burst / caution cross)
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (u.IsAlive && u.NeedImmediateRethink)
                {
                    u.NeedImmediateRethink = false;
                    RunAiDecisionForUnit(u);
                }
            }

            // 7. Periodic Utility AI pass (0.35s responsive cadence per D-004)
            _aiTimer += dt;
            if (_aiTimer >= Config.AiDecisionInterval)
            {
                _aiTimer -= Config.AiDecisionInterval;
                RunAiDecisionPass();
            }

            // Reset per-window attacker count cleanly every 1.2s
            _threatDecayWindowTimer += dt;
            if (_threatDecayWindowTimer >= 1.2f)
            {
                _threatDecayWindowTimer = 0f;
                for (int i = 0; i < Units.Count; i++)
                {
                    Units[i].IncomingAttackersCount = 0;
                }
            }

            // 8. Update Capture Points A & B
            bool pointFlipped = UpdateCapturePoint(PointA, dt) | UpdateCapturePoint(PointB, dt);

            // 9. Check automatic Tempo safety fallbacks
            CheckTempoAutoFallbacks(AttackerCommands, pointFlipped);
            CheckTempoAutoFallbacks(DefenderCommands, pointFlipped);

            // 10. Garbage-time fast-forward hint
            int aliveDef = CountAlive(TeamSide.Defender);
            int aliveAtk = CountAlive(TeamSide.Attacker);
            RecommendFastForward = (aliveDef == 0 && aliveAtk > 0) || (aliveAtk == 0 && aliveDef > 0);

            // 11. Victory / Defeat check
            EvaluateMatchEnd();
        }

        private void UpdateSynergyAnchorsAndWindows(TeamCommandState cmd)
        {
            int bestCore = -1;
            float bestCoreScore = -1f;
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (!u.IsAlive || u.Team != cmd.Team) continue;
                float s = u.EnergyPercent + (u.CarriedAirdrop != AirdropItemType.None ? 80f : 0f) + u.Spec.ArmorMitigation * 40f;
                if (s > bestCoreScore)
                {
                    bestCoreScore = s;
                    bestCore = u.UnitId;
                }
            }
            cmd.CoreAnchorUnitId = bestCore;

            if (cmd.SynergyWindowTimer > 0f || cmd.SynergyWindowCooldown > 0f) return;

            if (cmd.Synergy == SynergyPolicy.SyncBurst)
            {
                int focusTarget = FindPriorityExposedEnemy(cmd.Team);
                if (focusTarget >= 0)
                {
                    cmd.TriggerSynergyWindow(focusTarget, Config);
                    var target = GetUnit(focusTarget);
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.SynergyWindowTriggered,
                        Team = cmd.Team,
                        TargetUnitId = focusTarget,
                        ToPos = target != null ? target.Position : SimVec3.Zero,
                        Message = $"【同步集火】窗口开启 → 锁定 {target?.Spec.DisplayName}!"
                    });
                }
            }
            else if (cmd.Synergy == SynergyPolicy.AmbushPocket)
            {
                int trapTarget = FindEnemyInsidePocket(cmd.Team);
                if (trapTarget >= 0)
                {
                    cmd.TriggerSynergyWindow(trapTarget, Config);
                    var target = GetUnit(trapTarget);
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.SynergyWindowTriggered,
                        Team = cmd.Team,
                        TargetUnitId = trapTarget,
                        ToPos = target != null ? target.Position : SimVec3.Zero,
                        Message = $"【诱敌口袋】收口包夹 → {target?.Spec.DisplayName}!"
                    });
                }
            }
        }

        private int FindPriorityExposedEnemy(TeamSide team)
        {
            int bestId = -1;
            float bestScore = 0f;
            for (int i = 0; i < Units.Count; i++)
            {
                var e = Units[i];
                if (!e.IsAlive || e.Team == team) continue;
                int alliesWithLos = 0;
                for (int j = 0; j < Units.Count; j++)
                {
                    var a = Units[j];
                    if (!a.IsAlive || a.Team != team) continue;
                    if (SimVec3.Distance(a.Position, e.Position) <= a.Spec.MaxRange && Graph.HasLineOfSight(a.CurrentNodeId, e.CurrentNodeId))
                    {
                        alliesWithLos++;
                    }
                }
                if (alliesWithLos >= 2)
                {
                    float s = alliesWithLos * 20f + (100f - e.EnergyPercent) * 0.5f + (e.ArmorBreakMarkTimer > 0f ? 25f : 0f);
                    if (s > bestScore)
                    {
                        bestScore = s;
                        bestId = e.UnitId;
                    }
                }
            }
            return bestId;
        }

        private int FindEnemyInsidePocket(TeamSide team)
        {
            for (int i = 0; i < Units.Count; i++)
            {
                var e = Units[i];
                if (!e.IsAlive || e.Team == team) continue;
                var node = Graph.GetNode(e.CurrentNodeId);
                if (node != null && (node.Type == NodeType.CaptureA || node.Type == NodeType.CaptureB || node.Type == NodeType.AirdropZone))
                {
                    return e.UnitId;
                }
            }
            return -1;
        }

        private void UpdateBarriers(float dt)
        {
            for (int i = 0; i < Graph.Barriers.Count; i++)
            {
                var b = Graph.Barriers[i];
                if (!b.IsActive) continue;
                b.RemainingDuration -= dt;
                if (b.RemainingDuration <= 0f || b.CurrentHp <= 0f)
                {
                    var ownerTeam = b.OwnerTeam;
                    b.Deactivate();
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.BarrierDestroyed,
                        Team = ownerTeam,
                        NodeOrSlotId = b.BarrierId,
                        ToPos = b.Center,
                        Message = $"{b.Name} 解除"
                    });
                }
            }
        }

        private void UpdateUnits(float dt)
        {
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];

                if (!u.IsAlive)
                {
                    u.RespawnTimer -= dt;
                    if (u.RespawnTimer <= 0f) RespawnUnit(u);
                    continue;
                }

                // Cooldown, threat-decay & buff timers
                u.RecentDamageTaken = Math.Max(0f, u.RecentDamageTaken - 7.5f * dt);
                if (u.StanceSwitchCooldown > 0f) u.StanceSwitchCooldown = Math.Max(0f, u.StanceSwitchCooldown - dt);
                if (u.AttackCooldown > 0f) u.AttackCooldown = Math.Max(0f, u.AttackCooldown - dt);
                if (u.MeleeCooldown > 0f) u.MeleeCooldown = Math.Max(0f, u.MeleeCooldown - dt);
                if (u.DodgeCooldown > 0f) u.DodgeCooldown = Math.Max(0f, u.DodgeCooldown - dt);
                if (u.DodgeEvasionTimer > 0f) u.DodgeEvasionTimer = Math.Max(0f, u.DodgeEvasionTimer - dt);

                for (int s = 0; s < u.SkillCooldowns.Length; s++)
                {
                    if (u.SkillCooldowns[s] > 0f) u.SkillCooldowns[s] = Math.Max(0f, u.SkillCooldowns[s] - dt);
                }
                if (u.SiegeTimer > 0f)
                {
                    u.SiegeTimer -= dt;
                    if (u.SiegeTimer <= 0f) u.IsSieged = false;
                }
                if (u.OverdriveTimer > 0f) u.OverdriveTimer = Math.Max(0f, u.OverdriveTimer - dt);
                if (u.EmpSilencedTimer > 0f) u.EmpSilencedTimer = Math.Max(0f, u.EmpSilencedTimer - dt);
                if (u.DisruptedAimTimer > 0f) u.DisruptedAimTimer = Math.Max(0f, u.DisruptedAimTimer - dt);
                if (u.ArmorBreakMarkTimer > 0f) u.ArmorBreakMarkTimer = Math.Max(0f, u.ArmorBreakMarkTimer - dt);
                if (u.TacticalPulseBuffTimer > 0f) u.TacticalPulseBuffTimer = Math.Max(0f, u.TacticalPulseBuffTimer - dt);
                if (u.DroneBuffTimer > 0f) u.DroneBuffTimer = Math.Max(0f, u.DroneBuffTimer - dt);

                // Dynamic Melee Gap-Closing Movement (D-004)
                if (u.IsClosingForMelee && !u.IsRetreating)
                {
                    UpdateMeleePursuitMovement(u, dt);
                }
                else if (u.IsMoving)
                {
                    // Graph-edge movement (with retreat speed boost or tactical pulse buff)
                    float speedMult = u.TacticalPulseBuffTimer > 0f ? 1.20f : 1.0f;
                    if (u.IsRetreating) speedMult *= Config.RetreatSpeedMultiplier;
                    if (u.IsDodging) speedMult *= 1.45f;

                    u.MoveElapsed += dt * speedMult;
                    float t = u.MoveDuration > 0.01f ? SimMath.Clamp01(u.MoveElapsed / u.MoveDuration) : 1f;
                    SimVec3 nextPos = SimVec3.Lerp(u.MoveStartPos, u.MoveTargetPos, t);
                    if (u.IsLeaping)
                    {
                        nextPos.Y += (float)Math.Sin(t * Math.PI) * 3.8f;
                    }
                    u.Position = nextPos;

                    if (u.IsLeaping && u.OverdriveTimer <= 0f)
                    {
                        u.Energy = Math.Max(5f, u.Energy - Config.SprintBoostEnergyPerSec * dt);
                    }

                    if (t >= 1f)
                    {
                        u.IsMoving = false;
                        u.IsLeaping = false;
                        u.CurrentNodeId = u.NextStepNodeId;
                        u.Position = u.MoveTargetPos;

                        if (u.CurrentNodeId != u.DestinationNodeId)
                        {
                            StartNextMoveStep(u, u.DestinationNodeId, avoidEnemyDanger: u.IsRetreating);
                        }
                    }
                }
                else if (!u.IsSieged && u.CurrentTargetUnitId >= 0)
                {
                    // Subtle active hover-strafe around CoverSlot while in firefight so units feel agile & alive (D-004)
                    var slot = u.AssignedSlotId >= 0 ? Graph.GetSlot(u.AssignedSlotId) : null;
                    if (slot != null)
                    {
                        u.StrafePhase += dt * (1.8f + u.Spec.MobilityEvasion * 3.0f);
                        var right = new SimVec3(-u.Forward.Z, 0f, u.Forward.X).FlatNormalized;
                        float offset = (float)Math.Sin(u.StrafePhase) * (0.75f + u.Spec.MobilityEvasion * 2.2f);
                        SimVec3 desired = slot.Position + right * offset;
                        u.Position = SimVec3.Lerp(u.Position, desired, SimMath.Clamp01(dt * 4.5f));
                    }
                }

                // Repair Station Energy Recovery (GDD §3.2)
                var curNode = Graph.GetNode(u.CurrentNodeId);
                if (curNode != null && curNode.Type == NodeType.RepairStation && curNode.HomeTeam == u.Team && !u.IsMoving)
                {
                    float prevEnergy = u.Energy;
                    u.Energy = SimMath.Clamp(u.Energy + Config.RepairStationEnergyPerSec * dt, 0f, u.MaxEnergy);
                    if (u.WasRetreatingToRepair && prevEnergy < Config.RetreatResumeEnergyTarget && u.Energy >= Config.RetreatResumeEnergyTarget)
                    {
                        u.WasRetreatingToRepair = false;
                        u.IsRetreating = false;
                        u.Stats.SuccessfulRetreats++;
                    }
                }
                else if (!u.IsInCombat(MatchTime) && !u.IsMoving)
                {
                    u.Energy = SimMath.Clamp(u.Energy + Config.PassiveOutOfCombatRegen * dt, 0f, u.MaxEnergy);
                }

                // Airdrop pickup & delivery checks
                if (!u.IsMoving)
                {
                    if (Airdrop.State.Phase == AirdropPhase.Available && u.CurrentNodeId == Airdrop.State.NodeId)
                    {
                        Airdrop.TryPickup(u, MatchTime, Units, Config, Events, () =>
                        {
                            AttackerCommands.AirdropPriorityActive = false;
                            DefenderCommands.AirdropPriorityActive = false;
                        });
                    }
                    if (u.CarriedAirdrop != AirdropItemType.None)
                    {
                        Airdrop.TryDeliverCarriedItem(u, MatchTime, Units, Config, Events);
                    }
                }

                // Close-Quarters Melee Slash execution (D-004: prioritized automatically whenever an enemy is inside MeleeRange!)
                bool executedMelee = false;
                if (u.Spec.HasMeleeAttack && u.MeleeCooldown <= 0f && !u.IsRetreating)
                {
                    UnitState meleeTarget = FindInMeleeRangeEnemy(u);
                    if (meleeTarget != null)
                    {
                        ExecuteMeleeAttack(u, meleeTarget);
                        executedMelee = true;
                    }
                }

                // Primary ranged attack execution (skips if unit just slashed or is retreating)
                if (!executedMelee && !u.IsRetreating && u.AttackCooldown <= 0f && (!u.IsMoving || u.Spec.MobilityEvasion >= 0.30f || u.IsClosingForMelee))
                {
                    if (u.LastActionKind == (int)ActionKind.AttackBarrier && u.LastActionTargetId >= 0)
                    {
                        TryAttackBarrier(u, u.LastActionTargetId);
                    }
                    else if (u.CurrentTargetUnitId >= 0)
                    {
                        var target = GetUnit(u.CurrentTargetUnitId);
                        if (target != null && target.IsAlive && SimVec3.Distance(u.Position, target.Position) <= u.Spec.MaxRange
                            && Graph.HasLineOfSight(u.CurrentNodeId, target.CurrentNodeId))
                        {
                            ExecutePrimaryAttack(u, target);
                        }
                    }
                }
            }
        }

        private void UpdateMeleePursuitMovement(UnitState unit, float dt)
        {
            var target = GetUnit(unit.MeleeTargetUnitId);
            if (target == null || !target.IsAlive)
            {
                unit.IsClosingForMelee = false;
                return;
            }

            float dist = SimVec3.Distance(unit.Position, target.Position);
            unit.Forward = (target.Position - unit.Position).FlatNormalized;

            // Stop right inside comfortable melee strike radius (2.6m) and orbit-strafe slightly
            float desiredGap = Math.Max(2.2f, unit.Spec.MeleeRange * 0.58f);
            if (dist > desiredGap)
            {
                float speed = unit.Spec.MoveSpeed * 1.24f * (unit.TacticalPulseBuffTimer > 0f ? 1.18f : 1.0f);
                SimVec3 dir = (target.Position - unit.Position).Normalized;
                float stepDist = Math.Min(dist - desiredGap, speed * dt);
                unit.Position = unit.Position + dir * stepDist;
                unit.CurrentNodeId = FindClosestNodeId(unit.Position);
            }
            else
            {
                // Circle-strafe around melee opponent so close combat looks dynamic
                unit.StrafePhase += dt * 3.4f;
                var right = new SimVec3(-unit.Forward.Z, 0f, unit.Forward.X).FlatNormalized;
                SimVec3 orbitPos = target.Position - unit.Forward * desiredGap + right * ((float)Math.Sin(unit.StrafePhase) * 1.4f);
                orbitPos.Y = target.Position.Y;
                unit.Position = SimVec3.Lerp(unit.Position, orbitPos, SimMath.Clamp01(dt * 6f));
                unit.CurrentNodeId = FindClosestNodeId(unit.Position);
            }
        }

        private UnitState FindInMeleeRangeEnemy(UnitState unit)
        {
            if (unit.MeleeTargetUnitId >= 0)
            {
                var preferred = GetUnit(unit.MeleeTargetUnitId);
                if (preferred != null && preferred.IsAlive && SimVec3.Distance(unit.Position, preferred.Position) <= unit.Spec.MeleeRange)
                {
                    return preferred;
                }
            }

            UnitState closest = null;
            float bestDist = unit.Spec.MeleeRange;
            for (int i = 0; i < Units.Count; i++)
            {
                var e = Units[i];
                if (!e.IsAlive || e.Team == unit.Team) continue;
                float d = SimVec3.Distance(unit.Position, e.Position);
                if (d <= bestDist)
                {
                    bestDist = d;
                    closest = e;
                }
            }
            return closest;
        }

        public void RunAiDecisionPass()
        {
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].IsAlive) RunAiDecisionForUnit(Units[i]);
            }
        }

        private void RunAiDecisionForUnit(UnitState u)
        {
            var cmd = GetCommands(u.Team);
            var directive = CommandPriorityResolver.Resolve(u, cmd, Graph, Config, Airdrop.State.IsWarningOrAvailable);
            u.EffectiveCautionThreshold = directive.EffectiveCautionThreshold;
            u.IsOperatingIndependently = directive.IsOperatingIndependently;

            var decision = UtilityBrain.Decide(u, directive, cmd, Graph, Units, Airdrop.State, Config, Rng, MatchTime);

            u.LastActionKind = (int)decision.Kind;
            u.LastActionTargetId = decision.Kind == ActionKind.MoveToNode ? decision.TargetNodeId
                : decision.Kind == ActionKind.CastSkill ? decision.SkillIndex
                : decision.Kind == ActionKind.AttackBarrier ? decision.BarrierSlotId
                : decision.TargetUnitId;
            u.CurrentActionLabel = decision.Label;

            if (!string.IsNullOrEmpty(decision.ReasonBubble))
            {
                Events.Emit(new SimEvent
                {
                    Timestamp = MatchTime,
                    Type = SimEventType.ReasonBubble,
                    Team = u.Team,
                    SourceUnitId = u.UnitId,
                    ToPos = u.Position,
                    Message = decision.ReasonBubble
                });
            }

            ExecuteDecision(u, decision);
        }

        private void ExecuteDecision(UnitState unit, UtilityDecision decision)
        {
            switch (decision.Kind)
            {
                case ActionKind.HoldAndEngage:
                    unit.IsClosingForMelee = false;
                    unit.IsRetreating = false;
                    unit.CurrentTargetUnitId = decision.TargetUnitId;
                    break;

                case ActionKind.CloseInForMelee:
                    unit.IsSieged = false;
                    unit.IsRetreating = false;
                    unit.IsMoving = false;
                    unit.IsClosingForMelee = true;
                    unit.MeleeTargetUnitId = decision.TargetUnitId;
                    unit.CurrentTargetUnitId = decision.TargetUnitId;
                    break;

                case ActionKind.EvadeAndSeekCover:
                    ExecuteJetDodgeAndSeekCover(unit, decision);
                    break;

                case ActionKind.AttackBarrier:
                    unit.IsClosingForMelee = false;
                    unit.IsRetreating = false;
                    unit.CurrentTargetUnitId = -1;
                    break;

                case ActionKind.RetreatToRepair:
                    unit.WasRetreatingToRepair = true;
                    unit.IsRetreating = true;
                    unit.IsClosingForMelee = false;
                    unit.IsSieged = false;
                    unit.CurrentTargetUnitId = -1;
                    unit.MeleeTargetUnitId = -1;
                    if (unit.CurrentNodeId != decision.TargetNodeId && (!unit.IsMoving || unit.DestinationNodeId != decision.TargetNodeId))
                    {
                        StartNextMoveStep(unit, decision.TargetNodeId, avoidEnemyDanger: true);
                    }
                    break;

                case ActionKind.PursueAirdrop:
                case ActionKind.DeliverAirdrop:
                case ActionKind.MoveToNode:
                    unit.IsSieged = false;
                    unit.IsClosingForMelee = false;
                    unit.IsRetreating = false;
                    if (unit.CurrentNodeId != decision.TargetNodeId && (!unit.IsMoving || unit.DestinationNodeId != decision.TargetNodeId))
                    {
                        StartNextMoveStep(unit, decision.TargetNodeId, avoidEnemyDanger: unit.EnergyPercent < 60f);
                    }
                    break;

                case ActionKind.CastSkill:
                    unit.IsRetreating = false;
                    ExecuteSkill(unit, decision);
                    break;
            }
        }

        private void ExecuteJetDodgeAndSeekCover(UnitState unit, UtilityDecision decision)
        {
            unit.IsSieged = false;
            unit.IsClosingForMelee = false;
            unit.DodgeCooldown = Config.JetDodgeCooldown;
            unit.DodgeEvasionTimer = Config.JetDodgeDuration;
            if (unit.OverdriveTimer <= 0f)
            {
                unit.Energy = Math.Max(4f, unit.Energy - Config.JetDodgeEnergyCost);
            }
            unit.RecentDamageTaken *= 0.35f;
            unit.Stats.DodgesPerformed++;

            SimVec3 fromPos = unit.Position;
            var threat = GetUnit(decision.TargetUnitId);
            SimVec3 threatDir = threat != null
                ? (threat.Position - unit.Position).FlatNormalized
                : (unit.Team == TeamSide.Attacker ? new SimVec3(0f, 0f, 1f) : new SimVec3(0f, 0f, -1f));

            // If kiting away from a melee diver to a safer adjacent node, dash there directly
            if (decision.TargetNodeId != unit.CurrentNodeId)
            {
                StartNextMoveStep(unit, decision.TargetNodeId, avoidEnemyDanger: true);
            }
            else
            {
                // Lateral thruster sidestep into a better/fresh cover slot on the same node!
                int oldSlot = unit.AssignedSlotId;
                Graph.ReleaseUnitSlots(unit.UnitId);
                var newSlot = Graph.ReserveSlot(unit.CurrentNodeId, unit.UnitId, threatDir, excludeSlotId: oldSlot);
                SimVec3 dodgeTarget;
                if (newSlot != null)
                {
                    unit.AssignedSlotId = newSlot.SlotId;
                    dodgeTarget = newSlot.Position;
                }
                else
                {
                    var lateral = new SimVec3(-threatDir.Z, 0f, threatDir.X).FlatNormalized;
                    float sign = Rng.NextFloat01() > 0.5f ? 1f : -1f;
                    dodgeTarget = unit.Position + lateral * (3.2f * sign);
                }

                unit.MoveStartPos = unit.Position;
                unit.MoveTargetPos = dodgeTarget;
                unit.DestinationNodeId = unit.CurrentNodeId;
                unit.NextStepNodeId = unit.CurrentNodeId;
                unit.MoveElapsed = 0f;
                unit.MoveDuration = 0.32f;
                unit.IsMoving = true;
                unit.IsLeaping = false;
            }

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.UnitDodged,
                Team = unit.Team,
                SourceUnitId = unit.UnitId,
                FromPos = fromPos,
                ToPos = unit.MoveTargetPos,
                Message = $"{unit.Spec.DisplayName} 侧向喷射闪避"
            });
        }

        private void StartNextMoveStep(UnitState unit, int destinationNodeId, bool avoidEnemyDanger)
        {
            if (unit.CurrentNodeId == destinationNodeId) return;

            Func<int, float> dangerCost = null;
            if (avoidEnemyDanger)
            {
                dangerCost = nodeId => ComputeNodeEnemyDanger(nodeId, unit.Team);
            }

            if (!Graph.TryGetNextStep(unit.CurrentNodeId, destinationNodeId, unit.Spec.CanLeapHighGround,
                    out int nextNodeId, out bool requiresLeap, out _, dangerCost))
            {
                return;
            }

            var nextNode = Graph.GetNode(nextNodeId);
            if (nextNode == null) return;

            Graph.ReleaseUnitSlots(unit.UnitId);
            var threatDir = unit.Team == TeamSide.Attacker ? new SimVec3(0f, 0f, 1f) : new SimVec3(0f, 0f, -1f);
            var slot = Graph.ReserveSlot(nextNodeId, unit.UnitId, threatDir);
            SimVec3 targetPos = slot != null ? slot.Position : nextNode.Position;

            unit.AssignedSlotId = slot != null ? slot.SlotId : -1;
            unit.DestinationNodeId = destinationNodeId;
            unit.NextStepNodeId = nextNodeId;
            unit.MoveStartPos = unit.Position;
            unit.MoveTargetPos = targetPos;
            unit.MoveElapsed = 0f;
            float dist = SimVec3.Distance(unit.MoveStartPos, unit.MoveTargetPos);
            float moveSpeed = unit.Spec.MoveSpeed * (requiresLeap ? 1.45f : 1.0f);
            unit.MoveDuration = Math.Max(0.25f, dist / Math.Max(1f, moveSpeed));
            unit.IsMoving = true;
            unit.IsLeaping = requiresLeap;
            unit.Forward = (targetPos - unit.Position).FlatNormalized;

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.UnitMovedSlot,
                Team = unit.Team,
                SourceUnitId = unit.UnitId,
                NodeOrSlotId = unit.AssignedSlotId,
                FromPos = unit.MoveStartPos,
                ToPos = unit.MoveTargetPos,
                Value = requiresLeap ? 1f : 0f
            });
        }

        private float ComputeNodeEnemyDanger(int nodeId, TeamSide myTeam)
        {
            float danger = 0f;
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (!u.IsAlive || u.Team == myTeam) continue;
                if (u.CurrentNodeId == nodeId) danger += 28f;
            }
            return danger;
        }

        private int FindClosestNodeId(SimVec3 pos)
        {
            int bestId = Graph.Nodes[0].NodeId;
            float bestDist = float.PositiveInfinity;
            for (int i = 0; i < Graph.Nodes.Count; i++)
            {
                float d = SimVec3.FlatDistance(pos, Graph.Nodes[i].Position);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestId = Graph.Nodes[i].NodeId;
                }
            }
            return bestId;
        }

        private void ExecuteMeleeAttack(UnitState attacker, UnitState target)
        {
            attacker.Forward = (target.Position - attacker.Position).FlatNormalized;
            attacker.MeleeCooldown = attacker.Spec.MeleeInterval;
            attacker.AttackCooldown = Math.Max(attacker.AttackCooldown, attacker.Spec.MeleeInterval * 0.6f);
            attacker.LastMeleeSlashTime = MatchTime;
            attacker.Stats.MeleeHitsLanded++;

            if (attacker.Spec.MeleeDisruptDuration > 0f)
            {
                target.DisruptedAimTimer = Math.Max(target.DisruptedAimTimer, attacker.Spec.MeleeDisruptDuration);
            }

            var dmg = CombatResolver.ComputeDamage(attacker, target, attacker.Spec.MeleePower, Graph, Config, isMelee: true);
            CombatResolver.ApplyEnergyDamage(attacker, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.MeleeSlash,
                Team = attacker.Team,
                SourceUnitId = attacker.UnitId,
                TargetUnitId = target.UnitId,
                FromPos = attacker.Position,
                ToPos = target.Position,
                Value = dmg.FinalDamage
            });

            if (ejected) HandleUnitEjection(attacker, target);
        }

        private void ExecutePrimaryAttack(UnitState attacker, UnitState target)
        {
            attacker.Forward = (target.Position - attacker.Position).FlatNormalized;
            attacker.AttackCooldown = attacker.Spec.FireInterval;
            if (attacker.Spec.PrimaryAttackEnergyCost > 0f && attacker.OverdriveTimer <= 0f)
            {
                attacker.Energy = Math.Max(1f, attacker.Energy - attacker.Spec.PrimaryAttackEnergyCost);
            }

            var dmg = CombatResolver.ComputeDamage(attacker, target, attacker.Spec.BaseFirepower, Graph, Config, isMelee: false);
            CombatResolver.ApplyEnergyDamage(attacker, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.ShotFired,
                Team = attacker.Team,
                SourceUnitId = attacker.UnitId,
                TargetUnitId = target.UnitId,
                FromPos = attacker.Position,
                ToPos = target.Position,
                Value = dmg.FinalDamage
            });

            if (ejected) HandleUnitEjection(attacker, target);
        }

        private void TryAttackBarrier(UnitState attacker, int barrierId)
        {
            var barrier = Graph.GetBarrier(barrierId);
            if (barrier == null || !barrier.IsActive || barrier.OwnerTeam == attacker.Team) return;
            if (SimVec3.Distance(attacker.Position, barrier.Center) > attacker.Spec.MaxRange + 4f) return;

            attacker.Forward = (barrier.Center - attacker.Position).FlatNormalized;
            attacker.AttackCooldown = attacker.Spec.FireInterval;
            float dmg = attacker.Spec.BaseFirepower * (1f + attacker.Spec.ArmorPenetration * 0.5f);
            barrier.CurrentHp -= dmg;
            attacker.Stats.EffectiveDamageDealt += dmg;

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.ShotFired,
                Team = attacker.Team,
                SourceUnitId = attacker.UnitId,
                NodeOrSlotId = barrier.BarrierId,
                FromPos = attacker.Position,
                ToPos = barrier.Center,
                Value = dmg
            });
        }

        private void ExecuteSkill(UnitState caster, UtilityDecision decision)
        {
            if (decision.SkillIndex < 0 || decision.SkillIndex >= caster.Spec.Skills.Length) return;
            var skill = caster.Spec.Skills[decision.SkillIndex];
            if (!caster.CanCastSkill(decision.SkillIndex, skill.EnergyCost)) return;

            float paidEnergy = caster.OverdriveTimer > 0f ? 0f : skill.EnergyCost;
            caster.Energy = Math.Max(1f, caster.Energy - paidEnergy);
            caster.Stats.EnergySpentOnSkills += paidEnergy;
            caster.SkillCooldowns[decision.SkillIndex] = skill.Cooldown;

            SimVec3 targetPos = caster.Position;
            switch (skill.Kind)
            {
                case SkillKind.AssaultBurstDash:
                {
                    var target = GetUnit(decision.TargetUnitId);
                    if (target != null && target.IsAlive)
                    {
                        // Physically dash right into melee range of the target!
                        SimVec3 dir = (target.Position - caster.Position).FlatNormalized;
                        caster.Forward = dir;
                        caster.Position = target.Position - dir * 2.5f;
                        caster.Position.Y = target.Position.Y;
                        caster.CurrentNodeId = target.CurrentNodeId;
                        caster.IsMoving = false;
                        caster.IsClosingForMelee = true;
                        caster.MeleeTargetUnitId = target.UnitId;
                        caster.LastMeleeSlashTime = MatchTime;
                        caster.Stats.MeleeHitsLanded++;
                        targetPos = target.Position;

                        var dmg = CombatResolver.ComputeDamage(caster, target, skill.Power, Graph, Config, extraTracking: 0.25f, isMelee: true);
                        CombatResolver.ApplyEnergyDamage(caster, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);

                        Events.Emit(new SimEvent
                        {
                            Timestamp = MatchTime,
                            Type = SimEventType.MeleeSlash,
                            Team = caster.Team,
                            SourceUnitId = caster.UnitId,
                            TargetUnitId = target.UnitId,
                            FromPos = caster.Position,
                            ToPos = target.Position,
                            Value = dmg.FinalDamage
                        });

                        if (ejected) HandleUnitEjection(caster, target);
                    }
                    break;
                }

                case SkillKind.SkirmisherDisruptLeap:
                {
                    var target = GetUnit(decision.TargetUnitId);
                    if (target != null && target.IsAlive)
                    {
                        // Leap behind/beside target into melee strike range & disrupt aim!
                        SimVec3 dir = (target.Position - caster.Position).FlatNormalized;
                        caster.Forward = dir;
                        caster.Position = target.Position - dir * 2.4f;
                        caster.Position.Y = target.Position.Y;
                        caster.CurrentNodeId = target.CurrentNodeId;
                        caster.IsMoving = false;
                        caster.IsClosingForMelee = true;
                        caster.MeleeTargetUnitId = target.UnitId;
                        caster.LastMeleeSlashTime = MatchTime;
                        caster.Stats.MeleeHitsLanded++;
                        targetPos = target.Position;

                        target.DisruptedAimTimer = Math.Max(target.DisruptedAimTimer, skill.Duration);
                        var dmg = CombatResolver.ComputeDamage(caster, target, skill.Power, Graph, Config, isMelee: true);
                        CombatResolver.ApplyEnergyDamage(caster, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);

                        Events.Emit(new SimEvent
                        {
                            Timestamp = MatchTime,
                            Type = SimEventType.MeleeSlash,
                            Team = caster.Team,
                            SourceUnitId = caster.UnitId,
                            TargetUnitId = target.UnitId,
                            FromPos = caster.Position,
                            ToPos = target.Position,
                            Value = dmg.FinalDamage
                        });

                        if (ejected) HandleUnitEjection(caster, target);
                    }
                    break;
                }

                case SkillKind.BastionSiegeToggle:
                {
                    caster.IsSieged = true;
                    caster.SiegeTimer = skill.Duration;
                    caster.IsMoving = false;
                    break;
                }

                case SkillKind.SupportArmorPierceShot:
                {
                    var target = GetUnit(decision.TargetUnitId);
                    if (target != null && target.IsAlive)
                    {
                        targetPos = target.Position;
                        caster.Forward = (target.Position - caster.Position).FlatNormalized;
                        target.ArmorBreakMarkTimer = Math.Max(target.ArmorBreakMarkTimer, skill.Duration);
                        var dmg = CombatResolver.ComputeDamage(caster, target, skill.Power, Graph, Config, extraArmorPen: 0.30f, isMelee: false);
                        CombatResolver.ApplyEnergyDamage(caster, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);
                        if (ejected) HandleUnitEjection(caster, target);
                    }
                    break;
                }

                case SkillKind.CommanderEnergyBarrier:
                {
                    var slot = Graph.GetBarrier(decision.BarrierSlotId);
                    if (slot != null && !slot.IsActive)
                    {
                        slot.Activate(caster.Team, caster.UnitId, skill.DeployableHp, skill.Duration);
                        targetPos = slot.Center;
                        Events.Emit(new SimEvent
                        {
                            Timestamp = MatchTime,
                            Type = SimEventType.BarrierSpawned,
                            Team = caster.Team,
                            SourceUnitId = caster.UnitId,
                            NodeOrSlotId = slot.BarrierId,
                            FromPos = caster.Position,
                            ToPos = slot.Center,
                            Message = $"{caster.Spec.DisplayName} 部署 {slot.Name}"
                        });
                    }
                    break;
                }

                case SkillKind.CommanderTacticalPulse:
                {
                    for (int i = 0; i < Units.Count; i++)
                    {
                        var ally = Units[i];
                        if (ally.IsAlive && ally.Team == caster.Team && SimVec3.Distance(ally.Position, caster.Position) <= skill.Radius)
                        {
                            ally.TacticalPulseBuffTimer = Math.Max(ally.TacticalPulseBuffTimer, skill.Duration);
                        }
                    }
                    break;
                }
            }

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.SkillTriggered,
                Team = caster.Team,
                SourceUnitId = caster.UnitId,
                TargetUnitId = decision.TargetUnitId,
                FromPos = caster.Position,
                ToPos = targetPos,
                Value = paidEnergy,
                Message = $"{caster.Spec.DisplayName} 触发【{skill.Name}】"
            });
        }

        private void HandleUnitEjection(UnitState killer, UnitState victim)
        {
            Graph.ReleaseUnitSlots(victim.UnitId);
            victim.AssignedSlotId = -1;
            victim.RespawnTimer = victim.Team == TeamSide.Attacker ? Config.AttackerRespawnSeconds : Config.DefenderRespawnSeconds;

            if (victim.Team == TeamSide.Attacker)
            {
                AttackerTickets = Math.Max(0, AttackerTickets - Config.TicketLossPerAttackerEjection);
            }

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.UnitEjected,
                Team = victim.Team,
                SourceUnitId = killer != null ? killer.UnitId : -1,
                TargetUnitId = victim.UnitId,
                ToPos = victim.Position,
                Value = AttackerTickets,
                Message = $"{victim.Spec.DisplayName} 能量归零弹射出局！"
            });
        }

        private void RespawnUnit(UnitState unit)
        {
            int spawnId = unit.Team == TeamSide.Attacker
                ? GreyboxSector01MapFactory.NodeAttackerRepair
                : GreyboxSector01MapFactory.NodeDefenderRepair;
            var threatDir = unit.Team == TeamSide.Attacker ? new SimVec3(0f, 0f, 1f) : new SimVec3(0f, 0f, -1f);

            unit.IsAlive = true;
            unit.Energy = unit.MaxEnergy;
            unit.RecentDamageTaken = 0f;
            unit.IncomingAttackersCount = 0;
            unit.CurrentNodeId = spawnId;
            unit.DestinationNodeId = spawnId;
            unit.NextStepNodeId = spawnId;
            unit.IsMoving = false;
            unit.IsLeaping = false;
            unit.IsClosingForMelee = false;
            unit.IsRetreating = false;
            unit.IsSieged = false;
            unit.WasRetreatingToRepair = false;
            unit.EmpSilencedTimer = 0f;
            unit.DisruptedAimTimer = 0f;
            unit.ArmorBreakMarkTimer = 0f;

            var slot = Graph.ReserveSlot(spawnId, unit.UnitId, threatDir);
            unit.AssignedSlotId = slot != null ? slot.SlotId : -1;
            unit.Position = slot != null ? slot.Position : Graph.GetNode(spawnId).Position;

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.UnitRespawned,
                Team = unit.Team,
                SourceUnitId = unit.UnitId,
                ToPos = unit.Position,
                Message = $"{unit.Spec.DisplayName} 增援就位"
            });
        }

        private bool UpdateCapturePoint(CapturePointState point, float dt)
        {
            var pointNode = Graph.GetNode(point.NodeId);
            float capRadius = pointNode != null ? pointNode.Radius + 2.5f : 10f;
            int atk = 0;
            int def = 0;
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (!u.IsAlive || u.IsRetreating) continue;
                if (u.IsMoving && !u.IsClosingForMelee) continue;
                if (pointNode != null && SimVec3.FlatDistance(u.Position, pointNode.Position) > capRadius) continue;

                if (u.Team == TeamSide.Attacker)
                {
                    atk++;
                    u.Stats.CaptureSeconds += dt;
                }
                else if (u.Team == TeamSide.Defender)
                {
                    def++;
                    u.Stats.CaptureSeconds += dt;
                }
            }

            point.AttackersPresent = atk;
            point.DefendersPresent = def;

            if (atk > 0 && def == 0)
            {
                point.AttackerProgress = SimMath.Clamp(point.AttackerProgress + atk * Config.CaptureRatePerUnit * dt, 0f, 100f);
            }
            else if (def > 0 && atk == 0)
            {
                point.AttackerProgress = SimMath.Clamp(point.AttackerProgress - def * Config.CaptureRatePerUnit * dt, 0f, 100f);
            }

            TeamSide prevOwner = point.Owner;
            if (point.AttackerProgress >= 100f) point.Owner = TeamSide.Attacker;
            else if (point.AttackerProgress <= 0f) point.Owner = TeamSide.Defender;

            if (point.Owner != prevOwner)
            {
                var node = Graph.GetNode(point.NodeId);
                Events.Emit(new SimEvent
                {
                    Timestamp = MatchTime,
                    Type = SimEventType.PointOwnerChanged,
                    Team = point.Owner,
                    NodeOrSlotId = point.NodeId,
                    ToPos = node != null ? node.Position : SimVec3.Zero,
                    Message = $"据点 {point.Label} 易手 → {(point.Owner == TeamSide.Attacker ? "进攻方" : "防守方")}"
                });
                return true;
            }

            return false;
        }

        private void CheckTempoAutoFallbacks(TeamCommandState cmd, bool pointFlipped)
        {
            if (cmd.Tempo == TempoLevel.EmergencyRetreat)
            {
                bool anyAlive = false;
                bool allRecovered = true;
                for (int i = 0; i < Units.Count; i++)
                {
                    var u = Units[i];
                    if (!u.IsAlive || u.Team != cmd.Team || u.HoldRearguardOverride) continue;
                    anyAlive = true;
                    if (u.IsInCombat(MatchTime) || u.EnergyPercent < Config.RetreatRecoveryEnergyTarget)
                    {
                        allRecovered = false;
                        break;
                    }
                }

                if (anyAlive && allRecovered)
                {
                    cmd.ForceAutoRevertTempo(TempoLevel.ProbeRegroup, Units);
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.TempoAutoReverted,
                        Team = cmd.Team,
                        Message = "全员脱离交战并回补至安全线，自动转入【集结试探】"
                    });
                }
            }
            else if (cmd.Tempo == TempoLevel.FullPush)
            {
                TeamSide enemyTeam = cmd.Team == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
                bool enemyWiped = CountAlive(enemyTeam) == 0;
                if (cmd.FullPushRemainingTimer <= 0f || pointFlipped || enemyWiped)
                {
                    cmd.ForceAutoRevertTempo(TempoLevel.NormalSkirmish, Units);
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.TempoAutoReverted,
                        Team = cmd.Team,
                        Message = "【全军强开】窗口结束，自动回落【常规拉锯】防送头"
                    });
                }
            }
        }

        private void EvaluateMatchEnd()
        {
            if (PointA.Owner == TeamSide.Attacker && PointB.Owner == TeamSide.Attacker)
            {
                EndMatch(TeamSide.Attacker, "进攻方同时控制 A、B 双点，锁定战区获胜！");
            }
            else if (AttackerTickets <= 0)
            {
                EndMatch(TeamSide.Defender, "进攻方兵力值耗尽，防守方获胜！");
            }
            else if (MatchTime >= Config.MatchDurationSeconds)
            {
                EndMatch(TeamSide.Defender, "对局时间耗尽，防守方成功坚守战区！");
            }
        }

        private void EndMatch(TeamSide winner, string reason)
        {
            IsMatchOver = true;
            Winner = winner;
            EndReason = reason;
            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.MatchEnded,
                Team = winner,
                Message = reason
            });
        }

        public int CountAlive(TeamSide team)
        {
            int c = 0;
            for (int i = 0; i < Units.Count; i++)
            {
                if (Units[i].IsAlive && Units[i].Team == team) c++;
            }
            return c;
        }
    }
}
