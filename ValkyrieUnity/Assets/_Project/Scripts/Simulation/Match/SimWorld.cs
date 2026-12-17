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

        public readonly List<UnitState> Units = new List<UnitState>(10);
        public readonly TeamCommandState AttackerCommands;
        public readonly TeamCommandState DefenderCommands;
        public readonly CapturePointState PointA;
        public readonly CapturePointState PointB;

        private readonly OpponentCoachAI _defenderCoach = new OpponentCoachAI();
        private readonly OpponentCoachAI _attackerCoach = new OpponentCoachAI();
        private readonly SquadPlaybookDirector _attackerPlaybook = new SquadPlaybookDirector();
        private readonly SquadPlaybookDirector _defenderPlaybook = new SquadPlaybookDirector();

        public bool EnableDefenderCoachAI = true;
        public bool EnableAttackerCoachAI = false;
        public bool UseCardAndBuffAirdrops = true;

        public float MatchTime { get; private set; }
        public int AttackerTickets { get; private set; }
        public bool IsMatchOver { get; private set; }
        public TeamSide Winner { get; private set; } = TeamSide.Neutral;
        public string EndReason { get; private set; } = string.Empty;
        public bool RecommendFastForward { get; private set; }

        private float _aiTimer;
        private float _threatDecayWindowTimer;
        private float _coachCardTimer;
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

            AttackerCommands.ApplyFormationPreset(FormationPreset.Balanced, Units);
            DefenderCommands.ApplyFormationPreset(FormationPreset.Balanced, Units);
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
                _defenderCoach.Tick(dt, DefenderCommands, Units, Airdrop.State, PointA.Owner, PointA.AttackerProgress, PointB.Owner, PointB.AttackerProgress, Config);
            if (EnableAttackerCoachAI)
                _attackerCoach.Tick(dt, AttackerCommands, Units, Airdrop.State, PointA.Owner, PointA.AttackerProgress, PointB.Owner, PointB.AttackerProgress, Config);

            _coachCardTimer += dt;
            if (_coachCardTimer >= 1.25f)
            {
                _coachCardTimer = 0f;
                if (EnableDefenderCoachAI) TickCoachCardsAndInspire(DefenderCommands);
                if (EnableAttackerCoachAI) TickCoachCardsAndInspire(AttackerCommands);
            }

            // 1.5 Update Squad Playbook Directors (D-006: LureAndAmbush / FocusedAssassination)
            _attackerPlaybook.Tick(dt, MatchTime, AttackerCommands, Graph, Units, Config, Events);
            _defenderPlaybook.Tick(dt, MatchTime, DefenderCommands, Graph, Units, Config, Events);

            // 2. Update Core Anchor & Synergy Windows
            UpdateSynergyAnchorsAndWindows(AttackerCommands);
            UpdateSynergyAnchorsAndWindows(DefenderCommands);

            // 3. Update active Commander Barriers & Smoke Screens
            UpdateBarriers(dt);
            UpdateSmokeZones(dt);

            // 4. Update Airdrop lifecycle (D-006: random drop nodes yielding cards or team buffs)
            Airdrop.Tick(dt, MatchTime, Graph, Units, Config, Rng, Events, () =>
            {
                AttackerCommands.AirdropPriorityActive = false;
                DefenderCommands.AirdropPriorityActive = false;
            }, useCardAndBuffDrops: UseCardAndBuffAirdrops);

            // 5. Update Units (respawn, timers, movement, melee, dodge, repair, attacks, separation)
            UpdateUnits(dt);

            // 6. Reactive threat interrupts (D-004: immediate rethink on sudden burst / caution cross; never interrupt mid-leap)
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (u.IsAlive && u.NeedImmediateRethink && !u.IsLeaping)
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

            // Reset per-window distinct attacker mask cleanly every 1.5s
            _threatDecayWindowTimer += dt;
            if (_threatDecayWindowTimer >= 1.5f)
            {
                _threatDecayWindowTimer = 0f;
                for (int i = 0; i < Units.Count; i++)
                {
                    Units[i].RecentAttackerMask = 0UL;
                    Units[i].IncomingAttackersCount = 0;
                    Units[i].LastCrossfireTierNotified = 0;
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
                float s = u.EnergyPercent
                    + (u.CarriedAirdrop != AirdropItemType.None ? 80f : 0f)
                    + u.Spec.ArmorMitigation * 55f
                    + (u.Spec.OptimalRange < 28f ? 18f : -14f);
                if (s > bestCoreScore)
                {
                    bestCoreScore = s;
                    bestCore = u.UnitId;
                }
            }
            cmd.CoreAnchorUnitId = bestCore;

            // When SquadPlaybookDirector actively runs LureAndAmbush or FocusedAssassination, it owns synergy windows
            if (cmd.MainTactic != MainTactic.BalancedSkirmish) return;

            if (cmd.SynergyWindowTimer > 0f || cmd.SynergyWindowCooldown > 0f) return;

            if (cmd.Synergy == SynergyPolicy.SyncBurst)
            {
                int focusTarget = FindPriorityExposedEnemy(cmd.Team);
                if (focusTarget >= 0)
                {
                    cmd.TriggerSynergyWindow(focusTarget, Config);
                    FlagTeamSynergyRethink(cmd.Team);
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
                    FlagTeamSynergyRethink(cmd.Team);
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

        private void FlagTeamSynergyRethink(TeamSide team)
        {
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (u.IsAlive && u.Team == team && !u.IsOperatingIndependently)
                {
                    u.NeedImmediateRethink = true;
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
                if (node == null || (node.Type != NodeType.CaptureA && node.Type != NodeType.CaptureB && node.Type != NodeType.AirdropZone))
                {
                    continue;
                }

                int alliesReady = 0;
                for (int j = 0; j < Units.Count; j++)
                {
                    var a = Units[j];
                    if (!a.IsAlive || a.Team != team || a.IsOperatingIndependently) continue;
                    if (SimVec3.Distance(a.Position, e.Position) <= a.Spec.MaxRange + 6f
                        || Graph.HasDirectUnblockedPath(a.CurrentNodeId, e.CurrentNodeId, a.Spec.CanLeapHighGround))
                    {
                        alliesReady++;
                    }
                }
                if (alliesReady >= 2)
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
                    if (u.SiegeTimer <= 0f)
                    {
                        u.IsSieged = false;
                        u.SiegeNoTargetTimer = 0f;
                    }
                }
                if (u.IsSieged)
                {
                    var visEnemy = FindAnyVisibleEnemyInRange(u, u.Spec.MaxRange);
                    if (visEnemy == null)
                    {
                        u.SiegeNoTargetTimer += dt;
                        if (u.SiegeNoTargetTimer >= 1.8f)
                        {
                            u.IsSieged = false;
                            u.SiegeTimer = 0f;
                            u.SiegeNoTargetTimer = 0f;
                        }
                    }
                    else
                    {
                        u.SiegeNoTargetTimer = 0f;
                        if (u.EnergyPercent < 62f && IsRearFlankedClose(u, 7f))
                        {
                            u.IsSieged = false;
                            u.SiegeTimer = 0f;
                            u.SiegeNoTargetTimer = 0f;
                        }
                    }
                }
                else
                {
                    u.SiegeNoTargetTimer = 0f;
                }

                if (u.OverdriveTimer > 0f) u.OverdriveTimer = Math.Max(0f, u.OverdriveTimer - dt);
                if (u.EmpSilencedTimer > 0f) u.EmpSilencedTimer = Math.Max(0f, u.EmpSilencedTimer - dt);
                if (u.DisruptedAimTimer > 0f) u.DisruptedAimTimer = Math.Max(0f, u.DisruptedAimTimer - dt);
                if (u.ArmorBreakMarkTimer > 0f) u.ArmorBreakMarkTimer = Math.Max(0f, u.ArmorBreakMarkTimer - dt);
                if (u.TacticalPulseBuffTimer > 0f) u.TacticalPulseBuffTimer = Math.Max(0f, u.TacticalPulseBuffTimer - dt);
                if (u.DroneBuffTimer > 0f) u.DroneBuffTimer = Math.Max(0f, u.DroneBuffTimer - dt);
                if (u.InspiredTimer > 0f) u.InspiredTimer = Math.Max(0f, u.InspiredTimer - dt);
                if (u.AmbushExposedTimer > 0f) u.AmbushExposedTimer = Math.Max(0f, u.AmbushExposedTimer - dt);
                if (u.ShieldTimer > 0f)
                {
                    u.ShieldTimer -= dt;
                    if (u.ShieldTimer <= 0f)
                    {
                        u.Shield = 0f;
                        u.ShieldTimer = 0f;
                    }
                }

                // Emotion gauge update (D-006): rises while actively fighting, holds during brief lull, decays slowly when stagnant
                if (!u.IsInspired)
                {
                    float idleTime = Math.Min(MatchTime - u.LastCombatActivityTime, MatchTime - u.LastDamagedTime);
                    if (idleTime < 1.35f)
                    {
                        AddEmotion(u, Config.EmotionCombatGainPerSec * dt);
                    }
                    else if (idleTime > Config.EmotionStagnantGraceSeconds && u.Emotion > 0f)
                    {
                        float decayScale = u.Personality == PersonalityTag.Calm ? 0.65f : 1.0f;
                        u.Emotion = Math.Max(0f, u.Emotion - Config.EmotionDecayPerSec * decayScale * dt);
                        if (u.Emotion < 95f)
                        {
                            u.EmotionReadyNotified = false;
                        }
                    }
                }

                // Dynamic Melee Gap-Closing Movement (D-004)
                if (u.IsClosingForMelee && !u.IsRetreating)
                {
                    UpdateMeleePursuitMovement(u, dt);
                }
                else if (u.IsMoving)
                {
                    // Graph-edge movement (with retreat speed boost, tactical pulse, inspire & haste buffs)
                    var unitCmd = GetCommands(u.Team);
                    float speedMult = u.TacticalPulseBuffTimer > 0f ? 1.20f : 1.0f;
                    if (u.IsInspired) speedMult *= Config.InspireSpeedMultiplier;
                    if (unitCmd.HasTeamHaste) speedMult *= Config.TeamHasteSpeedMultiplier;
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
                    float resumeTarget = GetCommands(u.Team).Tempo == TempoLevel.FullPush ? 55f : Config.RetreatResumeEnergyTarget;
                    if (u.WasRetreatingToRepair && prevEnergy < resumeTarget && u.Energy >= resumeTarget)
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
                        Action<UnitState, AirdropState> handler = UseCardAndBuffAirdrops ? HandleCardOrBuffAirdropPickup : (Action<UnitState, AirdropState>)null;
                        Airdrop.TryPickup(u, MatchTime, Units, Config, Events, () =>
                        {
                            AttackerCommands.AirdropPriorityActive = false;
                            DefenderCommands.AirdropPriorityActive = false;
                        }, handler);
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

                // Primary ranged attack execution (allows opportunistic moving fire with heavy penalty per D-005)
                if (!executedMelee && !u.IsRetreating && !u.IsLeaping && u.AttackCooldown <= 0f)
                {
                    if (u.LastActionKind == (int)ActionKind.AttackBarrier && u.LastActionTargetId >= 0)
                    {
                        TryAttackBarrier(u, u.LastActionTargetId);
                    }
                    else
                    {
                        UnitState target = u.CurrentTargetUnitId >= 0 ? GetUnit(u.CurrentTargetUnitId) : null;
                        bool validTarget = target != null && target.IsAlive
                            && SimVec3.Distance(u.Position, target.Position) <= u.Spec.MaxRange
                            && Graph.HasLineOfSight(u.CurrentNodeId, target.CurrentNodeId);
                        if (!validTarget && u.IsMoving)
                        {
                            target = FindAnyVisibleEnemyInRange(u, u.Spec.OptimalRange);
                            validTarget = target != null;
                        }
                        if (validTarget)
                        {
                            bool suppressRanged = u.SuppressFireForAmbush && SimVec3.Distance(u.Position, target.Position) >= 11f;
                            if (!suppressRanged)
                            {
                                bool heavyMovingPenalty = u.IsMoving && u.Spec.MobilityEvasion < 0.25f;
                                ExecutePrimaryAttack(u, target, heavyMovingPenalty);
                            }
                        }
                    }
                }
            }

            ApplyUnitSeparation(dt);
        }

        private void ApplyUnitSeparation(float dt)
        {
            const float minSpacing = 1.7f;
            float minSq = minSpacing * minSpacing;
            float pushRate = Math.Min(1f, dt * 8f);

            for (int i = 0; i < Units.Count; i++)
            {
                var a = Units[i];
                if (!a.IsAlive || a.IsLeaping) continue;

                for (int j = i + 1; j < Units.Count; j++)
                {
                    var b = Units[j];
                    if (!b.IsAlive || b.IsLeaping) continue;
                    if (Math.Abs(a.Position.Y - b.Position.Y) > 1.2f) continue;

                    float dx = a.Position.X - b.Position.X;
                    float dz = a.Position.Z - b.Position.Z;
                    float sq = dx * dx + dz * dz;
                    if (sq >= minSq) continue;

                    float nx, nz, dist;
                    if (sq < 0.0001f)
                    {
                        float ang = a.UnitId * 1.9f;
                        nx = (float)Math.Cos(ang);
                        nz = (float)Math.Sin(ang);
                        dist = 0f;
                    }
                    else
                    {
                        dist = (float)Math.Sqrt(sq);
                        nx = dx / dist;
                        nz = dz / dist;
                    }

                    float overlap = Math.Min(0.6f, (minSpacing - dist) * pushRate);
                    if (a.IsSieged && !b.IsSieged)
                    {
                        b.Position = ClampArenaPos(new SimVec3(b.Position.X - nx * overlap, b.Position.Y, b.Position.Z - nz * overlap));
                    }
                    else if (b.IsSieged && !a.IsSieged)
                    {
                        a.Position = ClampArenaPos(new SimVec3(a.Position.X + nx * overlap, a.Position.Y, a.Position.Z + nz * overlap));
                    }
                    else
                    {
                        float half = overlap * 0.5f;
                        a.Position = ClampArenaPos(new SimVec3(a.Position.X + nx * half, a.Position.Y, a.Position.Z + nz * half));
                        b.Position = ClampArenaPos(new SimVec3(b.Position.X - nx * half, b.Position.Y, b.Position.Z - nz * half));
                    }
                }
            }
        }

        private static SimVec3 ClampArenaPos(SimVec3 p)
        {
            p.X = SimMath.Clamp(p.X, -38f, 38f);
            p.Z = SimMath.Clamp(p.Z, -40f, 40f);
            return p;
        }

        private UnitState FindAnyVisibleEnemyInRange(UnitState unit, float maxRange)
        {
            UnitState best = null;
            float bestDist = maxRange;
            for (int i = 0; i < Units.Count; i++)
            {
                var e = Units[i];
                if (!e.IsAlive || e.Team == unit.Team) continue;
                float d = SimVec3.Distance(unit.Position, e.Position);
                if (d <= bestDist && Graph.HasLineOfSight(unit.CurrentNodeId, e.CurrentNodeId))
                {
                    bestDist = d;
                    best = e;
                }
            }
            return best;
        }

        private bool IsRearFlankedClose(UnitState unit, float radius)
        {
            for (int i = 0; i < Units.Count; i++)
            {
                var e = Units[i];
                if (!e.IsAlive || e.Team == unit.Team) continue;
                if (SimVec3.Distance(unit.Position, e.Position) <= radius)
                {
                    SimVec3 dirToEnemy = (e.Position - unit.Position).FlatNormalized;
                    if (SimVec3.Dot(unit.Forward.FlatNormalized, dirToEnemy) < -0.35f)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private void UpdateMeleePursuitMovement(UnitState unit, float dt)
        {
            var target = GetUnit(unit.MeleeTargetUnitId);
            if (target == null || !target.IsAlive)
            {
                unit.IsClosingForMelee = false;
                return;
            }

            var targetNode = Graph.GetNode(target.CurrentNodeId);
            if ((targetNode != null && targetNode.Type == NodeType.RepairStation)
                || (Math.Abs(target.Position.Y - unit.Position.Y) > 2.2f && !unit.Spec.CanLeapHighGround))
            {
                unit.IsClosingForMelee = false;
                return;
            }

            // Never clip across active barriers or closed paths while pursuing melee (D-005)
            if (!Graph.HasDirectUnblockedPath(unit.CurrentNodeId, target.CurrentNodeId, unit.Spec.CanLeapHighGround))
            {
                unit.IsClosingForMelee = false;
                StartNextMoveStep(unit, target.CurrentNodeId, avoidEnemyDanger: false);
                return;
            }

            float dist = SimVec3.Distance(unit.Position, target.Position);
            unit.Forward = (target.Position - unit.Position).FlatNormalized;

            // Stop right inside comfortable melee strike radius (2.6m) and orbit-strafe slightly
            float desiredGap = Math.Max(2.2f, unit.Spec.MeleeRange * 0.58f);
            if (dist > desiredGap)
            {
                var unitCmd = GetCommands(unit.Team);
                float speed = unit.Spec.MoveSpeed * 1.24f * (unit.TacticalPulseBuffTimer > 0f ? 1.18f : 1.0f);
                if (unit.IsInspired) speed *= Config.InspireSpeedMultiplier;
                if (unitCmd.HasTeamHaste) speed *= Config.TeamHasteSpeedMultiplier;
                SimVec3 dir = (target.Position - unit.Position).Normalized;
                float stepDist = Math.Min(dist - desiredGap, speed * dt);
                unit.Position = ClampArenaPos(unit.Position + dir * stepDist);
                unit.CurrentNodeId = FindClosestNodeId(unit.Position);
            }
            else
            {
                // Circle-strafe around melee opponent so close combat looks dynamic
                unit.StrafePhase += dt * 3.4f;
                var right = new SimVec3(-unit.Forward.Z, 0f, unit.Forward.X).FlatNormalized;
                SimVec3 orbitPos = target.Position - unit.Forward * desiredGap + right * ((float)Math.Sin(unit.StrafePhase) * 1.4f);
                orbitPos.Y = target.Position.Y;
                unit.Position = ClampArenaPos(SimVec3.Lerp(unit.Position, orbitPos, SimMath.Clamp01(dt * 6f)));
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
                if (Units[i].IsAlive && !Units[i].IsLeaping) RunAiDecisionForUnit(Units[i]);
            }
        }

        private void RunAiDecisionForUnit(UnitState u)
        {
            var cmd = GetCommands(u.Team);
            int dropNodeId = Airdrop.State.IsWarningOrAvailable ? Airdrop.State.NodeId : -1;
            var directive = CommandPriorityResolver.Resolve(u, cmd, Graph, Config, Airdrop.State.IsWarningOrAvailable, dropNodeId);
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
                {
                    unit.IsSieged = false;
                    unit.IsRetreating = false;
                    unit.MeleeTargetUnitId = decision.TargetUnitId;
                    unit.CurrentTargetUnitId = decision.TargetUnitId;
                    Graph.ReleaseUnitSlots(unit.UnitId);
                    unit.AssignedSlotId = -1;

                    var meleeTarget = GetUnit(decision.TargetUnitId);
                    if (meleeTarget != null && meleeTarget.IsAlive &&
                        (!Graph.HasDirectUnblockedPath(unit.CurrentNodeId, meleeTarget.CurrentNodeId, unit.Spec.CanLeapHighGround)
                         || Math.Abs(meleeTarget.Position.Y - unit.Position.Y) > 1.2f))
                    {
                        unit.IsClosingForMelee = false;
                        if (!unit.IsMoving || unit.DestinationNodeId != meleeTarget.CurrentNodeId)
                        {
                            StartNextMoveStep(unit, meleeTarget.CurrentNodeId, avoidEnemyDanger: false);
                        }
                    }
                    else
                    {
                        unit.IsMoving = false;
                        unit.IsClosingForMelee = true;
                    }
                    break;
                }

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
                    TryTriggerDisengageDodge(unit);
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
                    if (!unit.WasRetreatingToRepair && GetCommands(unit.Team).Tempo != TempoLevel.EmergencyRetreat)
                    {
                        unit.IsRetreating = false;
                    }
                    ExecuteSkill(unit, decision);
                    break;
            }
        }

        private void TryTriggerDisengageDodge(UnitState unit)
        {
            if (unit.DodgeCooldown > 0f || unit.IsSieged || unit.IsLeaping) return;
            if (unit.Energy <= Config.JetDodgeEnergyCost + 8f) return;

            bool underThreat = unit.RecentDamageTaken >= 8f || unit.IncomingAttackersCount >= 2;
            if (!underThreat)
            {
                for (int i = 0; i < Units.Count; i++)
                {
                    var e = Units[i];
                    if (e.IsAlive && e.Team != unit.Team && SimVec3.Distance(unit.Position, e.Position) < 9.5f)
                    {
                        underThreat = true;
                        break;
                    }
                }
            }
            if (!underThreat) return;

            unit.DodgeCooldown = Config.JetDodgeCooldown * (unit.Spec.MobilityEvasion < 0.10f ? 1.65f : 1.0f);
            unit.DodgeEvasionTimer = Config.JetDodgeDuration;
            if (unit.OverdriveTimer <= 0f)
            {
                unit.Energy = Math.Max(4f, unit.Energy - Config.JetDodgeEnergyCost);
            }
            unit.RecentDamageTaken *= 0.35f;
            unit.Stats.DodgesPerformed++;

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.UnitDodged,
                Team = unit.Team,
                SourceUnitId = unit.UnitId,
                FromPos = unit.Position,
                ToPos = unit.Position,
                Message = $"{unit.Spec.DisplayName} 脱离喷射闪避"
            });
        }

        private void ExecuteJetDodgeAndSeekCover(UnitState unit, UtilityDecision decision)
        {
            unit.IsSieged = false;
            unit.IsClosingForMelee = false;
            unit.DodgeCooldown = Config.JetDodgeCooldown * (unit.Spec.MobilityEvasion < 0.10f ? 1.65f : 1.0f);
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
                    dodgeTarget = ClampArenaPos(unit.Position + lateral * (3.2f * sign));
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
            var slot = Graph.ReserveSlot(nextNodeId, unit.UnitId, threatDir, formationRow: (int)unit.FormationRow);
            SimVec3 targetPos;
            if (slot != null)
            {
                targetPos = slot.Position;
            }
            else
            {
                float angle = unit.UnitId * 2.3999632f;
                targetPos = nextNode.Position + new SimVec3((float)Math.Cos(angle) * 2.2f, 0f, (float)Math.Sin(angle) * 2.2f);
            }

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
                var n = Graph.Nodes[i];
                float d = SimVec3.FlatDistance(pos, n.Position) + Math.Abs(pos.Y - n.Elevation) * 10f;
                if (d < bestDist)
                {
                    bestDist = d;
                    bestId = n.NodeId;
                }
            }
            return bestId;
        }

        private bool HasProtectCoreAura(UnitState target)
        {
            var cmd = GetCommands(target.Team);
            if (cmd.Synergy != SynergyPolicy.ProtectCore || cmd.CoreAnchorUnitId < 0) return false;
            if (target.UnitId == cmd.CoreAnchorUnitId)
            {
                for (int i = 0; i < Units.Count; i++)
                {
                    var a = Units[i];
                    if (a.IsAlive && a.Team == target.Team && a.UnitId != target.UnitId
                        && SimVec3.Distance(a.Position, target.Position) <= 12f)
                    {
                        return true;
                    }
                }
                return false;
            }
            var core = GetUnit(cmd.CoreAnchorUnitId);
            return core != null && core.IsAlive && SimVec3.Distance(target.Position, core.Position) <= 12f;
        }

        private void ExecuteMeleeAttack(UnitState attacker, UnitState target)
        {
            attacker.Forward = (target.Position - attacker.Position).FlatNormalized;
            float interval = attacker.Spec.MeleeInterval * (attacker.TacticalPulseBuffTimer > 0f ? 0.85f : 1.0f);
            if (attacker.IsInspired) interval *= Config.InspireAttackIntervalMultiplier;
            attacker.MeleeCooldown = interval;
            attacker.AttackCooldown = Math.Max(attacker.AttackCooldown, interval * 0.6f);
            attacker.LastMeleeSlashTime = MatchTime;
            attacker.Stats.MeleeHitsLanded++;

            if (attacker.Spec.MeleeDisruptDuration > 0f)
            {
                target.DisruptedAimTimer = Math.Max(target.DisruptedAimTimer, attacker.Spec.MeleeDisruptDuration);
            }

            var dmg = CombatResolver.ComputeDamage(attacker, target, attacker.Spec.MeleePower, Graph, Config,
                isMelee: true, hasProtectCoreAura: HasProtectCoreAura(target),
                isAttackerOverloaded: GetCommands(attacker.Team).HasTeamOverload,
                isAmbushExposed: target.AmbushExposedTimer > 0f);
            CombatResolver.ApplyEnergyDamage(attacker, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);
            OnPostDamageEmotionAndCrossfire(attacker, target, dmg.FinalDamage, ejected);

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

        private void ExecutePrimaryAttack(UnitState attacker, UnitState target, bool isMovingFirePenalty = false)
        {
            attacker.Forward = (target.Position - attacker.Position).FlatNormalized;
            float interval = attacker.Spec.FireInterval * (attacker.TacticalPulseBuffTimer > 0f ? 0.85f : 1.0f);
            if (attacker.IsInspired) interval *= Config.InspireAttackIntervalMultiplier;
            attacker.AttackCooldown = interval;
            if (attacker.Spec.PrimaryAttackEnergyCost > 0f && attacker.OverdriveTimer <= 0f)
            {
                attacker.Energy = Math.Max(1f, attacker.Energy - attacker.Spec.PrimaryAttackEnergyCost);
            }

            var dmg = CombatResolver.ComputeDamage(attacker, target, attacker.Spec.BaseFirepower, Graph, Config,
                isMelee: false, isMovingFirePenalty: isMovingFirePenalty, hasProtectCoreAura: HasProtectCoreAura(target),
                isAttackerOverloaded: GetCommands(attacker.Team).HasTeamOverload,
                isAmbushExposed: target.AmbushExposedTimer > 0f);
            CombatResolver.ApplyEnergyDamage(attacker, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);
            OnPostDamageEmotionAndCrossfire(attacker, target, dmg.FinalDamage, ejected);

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
            float costMult = GetSkillEnergyCostMultiplier(caster);
            if (!caster.CanCastSkill(decision.SkillIndex, skill.EnergyCost, costMult)) return;

            float paidEnergy = caster.OverdriveTimer > 0f ? 0f : skill.EnergyCost * costMult;
            caster.Energy = Math.Max(1f, caster.Energy - paidEnergy);
            caster.Stats.EnergySpentOnSkills += paidEnergy;
            caster.SkillCooldowns[decision.SkillIndex] = skill.Cooldown;
            caster.LastCombatActivityTime = MatchTime;
            AddEmotion(caster, Config.EmotionSkillCastGain);
            bool casterOverloaded = GetCommands(caster.Team).HasTeamOverload;

            SimVec3 targetPos = caster.Position;
            switch (skill.Kind)
            {
                case SkillKind.AssaultBurstDash:
                {
                    var target = GetUnit(decision.TargetUnitId);
                    if (target != null && target.IsAlive)
                    {
                        Graph.ReleaseUnitSlots(caster.UnitId);
                        caster.AssignedSlotId = -1;

                        // Physically dash right into melee range of the target!
                        SimVec3 dir = (target.Position - caster.Position).FlatNormalized;
                        SimVec3 impactCenter = target.Position;
                        int primaryId = target.UnitId;
                        caster.Forward = dir;
                        caster.Position = ClampArenaPos(new SimVec3(impactCenter.X - dir.X * 2.5f, impactCenter.Y, impactCenter.Z - dir.Z * 2.5f));
                        caster.CurrentNodeId = target.CurrentNodeId;
                        caster.IsMoving = false;
                        caster.IsLeaping = false;
                        caster.IsClosingForMelee = true;
                        caster.MeleeTargetUnitId = primaryId;
                        caster.LastMeleeSlashTime = MatchTime;
                        caster.Stats.MeleeHitsLanded++;
                        targetPos = impactCenter;

                        var dmg = CombatResolver.ComputeDamage(caster, target, skill.Power, Graph, Config,
                            extraTracking: 0.25f, isMelee: true, hasProtectCoreAura: HasProtectCoreAura(target),
                            isAttackerOverloaded: casterOverloaded, isAmbushExposed: target.AmbushExposedTimer > 0f);
                        CombatResolver.ApplyEnergyDamage(caster, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);
                        OnPostDamageEmotionAndCrossfire(caster, target, dmg.FinalDamage, ejected);

                        Events.Emit(new SimEvent
                        {
                            Timestamp = MatchTime,
                            Type = SimEventType.MeleeSlash,
                            Team = caster.Team,
                            SourceUnitId = caster.UnitId,
                            TargetUnitId = primaryId,
                            FromPos = caster.Position,
                            ToPos = impactCenter,
                            Value = dmg.FinalDamage
                        });

                        if (ejected) HandleUnitEjection(caster, target);

                        // AoE pulse slash splash to nearby enemies within skill.Radius (GDD §4.2 & D-005)
                        for (int i = 0; i < Units.Count; i++)
                        {
                            var other = Units[i];
                            if (!other.IsAlive || other.Team == caster.Team || other.UnitId == primaryId) continue;
                            if (Math.Abs(other.Position.Y - caster.Position.Y) > 2.2f) continue;
                            if (SimVec3.Distance(other.Position, impactCenter) > skill.Radius) continue;

                            var splashDmg = CombatResolver.ComputeDamage(caster, other, skill.Power * 0.58f, Graph, Config,
                                extraTracking: 0.25f, isMelee: true, hasProtectCoreAura: HasProtectCoreAura(other),
                                isAttackerOverloaded: casterOverloaded, isAmbushExposed: other.AmbushExposedTimer > 0f);
                            CombatResolver.ApplyEnergyDamage(caster, other, splashDmg.FinalDamage, MatchTime, Events, out bool splashEjected);
                            OnPostDamageEmotionAndCrossfire(caster, other, splashDmg.FinalDamage, splashEjected);

                            Events.Emit(new SimEvent
                            {
                                Timestamp = MatchTime,
                                Type = SimEventType.MeleeSlash,
                                Team = caster.Team,
                                SourceUnitId = caster.UnitId,
                                TargetUnitId = other.UnitId,
                                FromPos = caster.Position,
                                ToPos = other.Position,
                                Value = splashDmg.FinalDamage
                            });

                            if (splashEjected) HandleUnitEjection(caster, other);
                        }
                    }
                    break;
                }

                case SkillKind.SkirmisherDisruptLeap:
                {
                    var target = GetUnit(decision.TargetUnitId);
                    if (target != null && target.IsAlive)
                    {
                        Graph.ReleaseUnitSlots(caster.UnitId);
                        caster.AssignedSlotId = -1;

                        // Leap behind target into melee strike range to naturally trigger rear-flank & disrupt aim (D-005)
                        SimVec3 landPos = target.Position - target.Forward.FlatNormalized * 2.3f;
                        landPos.Y = target.Position.Y;
                        caster.Position = ClampArenaPos(landPos);
                        caster.Forward = (target.Position - caster.Position).FlatNormalized;
                        caster.CurrentNodeId = target.CurrentNodeId;
                        caster.IsMoving = false;
                        caster.IsLeaping = false;
                        caster.IsClosingForMelee = true;
                        caster.MeleeTargetUnitId = target.UnitId;
                        caster.LastMeleeSlashTime = MatchTime;
                        caster.Stats.MeleeHitsLanded++;
                        targetPos = target.Position;

                        target.DisruptedAimTimer = Math.Max(target.DisruptedAimTimer, skill.Duration);
                        var dmg = CombatResolver.ComputeDamage(caster, target, skill.Power, Graph, Config,
                            isMelee: true, hasProtectCoreAura: HasProtectCoreAura(target),
                            isAttackerOverloaded: casterOverloaded, isAmbushExposed: target.AmbushExposedTimer > 0f);
                        CombatResolver.ApplyEnergyDamage(caster, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);
                        OnPostDamageEmotionAndCrossfire(caster, target, dmg.FinalDamage, ejected);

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
                    caster.SiegeNoTargetTimer = 0f;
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
                        var dmg = CombatResolver.ComputeDamage(caster, target, skill.Power, Graph, Config,
                            extraArmorPen: 0.30f, isMelee: false, hasProtectCoreAura: HasProtectCoreAura(target),
                            isAttackerOverloaded: casterOverloaded, isAmbushExposed: target.AmbushExposedTimer > 0f);
                        CombatResolver.ApplyEnergyDamage(caster, target, dmg.FinalDamage, MatchTime, Events, out bool ejected);
                        OnPostDamageEmotionAndCrossfire(caster, target, dmg.FinalDamage, ejected);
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
                            ally.AttackCooldown *= 0.85f;
                            ally.MeleeCooldown *= 0.85f;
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
            unit.Shield = 0f;
            unit.ShieldTimer = 0f;
            unit.Emotion = 0f;
            unit.EmotionReadyNotified = false;
            unit.InspiredTimer = 0f;
            unit.AmbushExposedTimer = 0f;
            unit.LastCrossfireTierNotified = 0;
            unit.ActivePlaybookRole = PlaybookRole.None;
            unit.SuppressFireForAmbush = false;
            unit.RecentDamageTaken = 0f;
            unit.RecentAttackerMask = 0UL;
            unit.IncomingAttackersCount = 0;
            unit.SiegeNoTargetTimer = 0f;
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

        private static float ComputeCaptureStackFactor(int count)
        {
            switch (count)
            {
                case 0: return 0f;
                case 1: return 1.0f;
                case 2: return 1.65f;
                case 3: return 2.15f;
                case 4: return 2.50f;
                default: return 2.80f;
            }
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
                float rate = ComputeCaptureStackFactor(atk) * Config.CaptureRatePerUnit;
                point.AttackerProgress = SimMath.Clamp(point.AttackerProgress + rate * dt, 0f, 100f);
            }
            else if (def > 0 && atk == 0)
            {
                float rate = ComputeCaptureStackFactor(def) * Config.CaptureRatePerUnit;
                point.AttackerProgress = SimMath.Clamp(point.AttackerProgress - rate * dt, 0f, 100f);
            }
            else if (atk == 0 && def == 0 && point.AttackerProgress > 0f && point.AttackerProgress < 100f)
            {
                if (point.Owner == TeamSide.Attacker)
                {
                    point.AttackerProgress = Math.Min(100f, point.AttackerProgress + Config.CaptureDecayRate * dt);
                }
                else
                {
                    point.AttackerProgress = Math.Max(0f, point.AttackerProgress - Config.CaptureDecayRate * dt);
                }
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
                int repairNodeId = cmd.Team == TeamSide.Attacker
                    ? GreyboxSector01MapFactory.NodeAttackerRepair
                    : GreyboxSector01MapFactory.NodeDefenderRepair;

                bool anyAlive = false;
                bool allRecovered = true;
                for (int i = 0; i < Units.Count; i++)
                {
                    var u = Units[i];
                    if (!u.IsAlive || u.Team != cmd.Team || u.HoldRearguardOverride) continue;
                    anyAlive = true;

                    bool atRepair = u.CurrentNodeId == repairNodeId;
                    bool threatenedNearby = false;
                    if (!atRepair)
                    {
                        for (int j = 0; j < Units.Count; j++)
                        {
                            var e = Units[j];
                            if (e.IsAlive && e.Team != cmd.Team
                                && SimVec3.Distance(u.Position, e.Position) <= 18f
                                && Graph.HasLineOfSight(u.CurrentNodeId, e.CurrentNodeId))
                            {
                                threatenedNearby = true;
                                break;
                            }
                        }
                    }

                    if (u.IsInCombat(MatchTime) || u.EnergyPercent < Config.RetreatRecoveryEnergyTarget || (!atRepair && threatenedNearby))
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

        // --- D-006: Emotion / Inspire / Tactical Cards / Team Buffs / Playbook API ---

        private float GetSkillEnergyCostMultiplier(UnitState unit)
        {
            float mult = 1f;
            if (unit.IsInspired) mult *= Config.InspireSkillEnergyCostMultiplier;
            if (GetCommands(unit.Team).HasTeamOverload) mult *= Config.TeamOverloadSkillCostMultiplier;
            return mult;
        }

        private void UpdateSmokeZones(float dt)
        {
            for (int i = 0; i < Graph.Nodes.Count; i++)
            {
                var n = Graph.Nodes[i];
                if (n.SmokeTimer > 0f)
                {
                    n.SmokeTimer = Math.Max(0f, n.SmokeTimer - dt);
                }
            }
        }

        public void AddEmotion(UnitState unit, float baseAmount)
        {
            if (unit == null || !unit.IsAlive || unit.IsInspired || baseAmount <= 0f) return;

            float mult = 1.0f;
            if (unit.Personality == PersonalityTag.Aggressive) mult *= 1.20f;
            else if (unit.Personality == PersonalityTag.Steady) mult *= 1.05f;
            if (GetCommands(unit.Team).HasTeamHaste) mult *= Config.TeamHasteEmotionGainMultiplier;

            unit.Emotion = SimMath.Clamp(unit.Emotion + baseAmount * mult, 0f, Config.MaxEmotion);
            if (unit.Emotion >= Config.MaxEmotion - 0.05f && !unit.EmotionReadyNotified)
            {
                unit.Emotion = Config.MaxEmotion;
                unit.EmotionReadyNotified = true;
                Events.Emit(new SimEvent
                {
                    Timestamp = MatchTime,
                    Type = SimEventType.EmotionReady,
                    Team = unit.Team,
                    SourceUnitId = unit.UnitId,
                    ToPos = unit.Position,
                    Message = $"★ {unit.Spec.DisplayName} 情绪已满，可触发【激励】！"
                });
            }
        }

        private void OnPostDamageEmotionAndCrossfire(UnitState attacker, UnitState target, float finalDamage, bool ejected)
        {
            if (attacker != null && attacker.IsAlive)
            {
                AddEmotion(attacker, Config.EmotionHitDealtGain);
                if (ejected)
                {
                    AddEmotion(attacker, Config.EmotionEjectionBonus);
                }
            }

            if (target != null && target.IsAlive)
            {
                float takenMult = target.Personality == PersonalityTag.Cautious ? 1.15f : 1.0f;
                AddEmotion(target, (finalDamage / 10f) * Config.EmotionDamageTakenPer10 * takenMult);

                int tier = target.IncomingAttackersCount >= 3 ? 3 : (target.IncomingAttackersCount == 2 ? 2 : 0);
                if (tier > target.LastCrossfireTierNotified)
                {
                    target.LastCrossfireTierNotified = tier;
                    string label = tier >= 3 ? "三面围攻! 破掩体 +32%" : "交叉火力! +16%";
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.CrossfireTriggered,
                        Team = attacker != null ? attacker.Team : TeamSide.Neutral,
                        SourceUnitId = attacker != null ? attacker.UnitId : -1,
                        TargetUnitId = target.UnitId,
                        ToPos = target.Position,
                        Value = tier,
                        Message = label
                    });
                    if (tier >= 3)
                    {
                        Events.Emit(new SimEvent
                        {
                            Timestamp = MatchTime,
                            Type = SimEventType.ReasonBubble,
                            Team = target.Team,
                            SourceUnitId = target.UnitId,
                            ToPos = target.Position,
                            Message = label
                        });
                    }
                }
            }
        }

        public bool TryInspireUnit(TeamSide team, int unitId)
        {
            var unit = GetUnit(unitId);
            if (unit == null || !unit.IsAlive || unit.Team != team) return false;
            if (!unit.IsEmotionFull || unit.IsInspired) return false;

            unit.Emotion = 0f;
            unit.EmotionReadyNotified = false;
            unit.InspiredTimer = Config.InspireDurationSeconds;
            unit.DisruptedAimTimer = 0f;
            unit.EmpSilencedTimer = Math.Max(0f, unit.EmpSilencedTimer - 1.5f);
            unit.AttackCooldown *= 0.5f;
            unit.MeleeCooldown *= 0.5f;
            unit.NeedImmediateRethink = true;
            unit.LastCombatActivityTime = MatchTime;
            unit.Stats.TimesInspired++;

            // Single-button Inspire automatically adapts secondary perk to unit's current role/state
            string bubble;
            if (unit.IsRetreating || unit.WasRetreatingToRepair || unit.EnergyPercent < 32f)
            {
                GrantShield(unit, Config.InspireEmergencyShield, Config.ShieldDefaultDuration);
                unit.DodgeEvasionTimer = Math.Max(unit.DodgeEvasionTimer, 0.9f);
                bubble = "收到！紧急突围！";
            }
            else if (unit.Spec.Direction == DesignDirection.Bastion || unit.ActivePlaybookRole == PlaybookRole.Bait)
            {
                GrantShield(unit, Config.InspireTankShield, Config.ShieldDefaultDuration);
                bubble = "高燃！交给我顶住！";
            }
            else if (unit.Spec.Direction == DesignDirection.Commander)
            {
                GrantShield(unit, Config.InspireCommanderShield, Config.ShieldDefaultDuration);
                for (int i = 0; i < Units.Count; i++)
                {
                    var ally = Units[i];
                    if (ally.IsAlive && ally.Team == team && SimVec3.Distance(ally.Position, unit.Position) <= 22f)
                    {
                        ally.TacticalPulseBuffTimer = Math.Max(ally.TacticalPulseBuffTimer, 3.8f);
                    }
                }
                bubble = "全队同步响应！";
            }
            else
            {
                unit.OverdriveTimer = Math.Max(unit.OverdriveTimer, Config.InspireDpsOverdriveSeconds);
                unit.DodgeCooldown = 0f;
                bubble = "情绪拉满！上！";
            }

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.UnitInspired,
                Team = team,
                SourceUnitId = unit.UnitId,
                ToPos = unit.Position,
                Value = Config.InspireDurationSeconds,
                Message = $"⚡ 激励【{unit.Spec.DisplayName}】进入高燃态 ({Config.InspireDurationSeconds:F1}s)！"
            });
            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.ReasonBubble,
                Team = team,
                SourceUnitId = unit.UnitId,
                ToPos = unit.Position,
                Message = bubble
            });

            RunAiDecisionForUnit(unit);
            return true;
        }

        private static void GrantShield(UnitState unit, float amount, float duration)
        {
            unit.Shield = Math.Max(unit.Shield, amount);
            unit.ShieldTimer = Math.Max(unit.ShieldTimer, duration);
        }

        public void DealStarterCards(TeamSide team, IReadOnlyList<TacticalCardType> cards)
        {
            var cmd = GetCommands(team);
            cmd.CardHand.Clear();
            if (cards == null) return;

            int limit = Math.Min(cards.Count, Config.MaxStarterCards);
            for (int i = 0; i < limit; i++)
            {
                if (cmd.TryAddCard(cards[i], Config.MaxCardHandSize, out var added))
                {
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.CardDealt,
                        Team = team,
                        NodeOrSlotId = added.InstanceId,
                        Value = (float)added.Type,
                        Message = $"起手卡牌：【{TacticalCardCatalog.GetCardName(added.Type)}】"
                    });
                }
            }
        }

        private void HandleCardOrBuffAirdropPickup(UnitState unit, AirdropState drop)
        {
            AddEmotion(unit, Config.EmotionAirdropBonus);
            var cmd = GetCommands(unit.Team);

            if (drop.IsBuffDrop && drop.PendingBuffType != TeamBuffType.None)
            {
                ApplyTeamBuff(unit.Team, drop.PendingBuffType, "空投");
                return;
            }

            TacticalCardType cardType = drop.PendingCardType != TacticalCardType.None
                ? drop.PendingCardType
                : TacticalCardCatalog.RollRandomCard(Rng);

            if (cmd.TryAddCard(cardType, Config.MaxCardHandSize, out var added))
            {
                Events.Emit(new SimEvent
                {
                    Timestamp = MatchTime,
                    Type = SimEventType.CardDealt,
                    Team = unit.Team,
                    SourceUnitId = unit.UnitId,
                    NodeOrSlotId = added.InstanceId,
                    ToPos = unit.Position,
                    Value = (float)added.Type,
                    Message = $"获得卡牌：【{TacticalCardCatalog.GetCardName(added.Type)}】"
                });
            }
            else
            {
                // Hand full overflow -> grant modest team energy & emotion so contesting drops always pays off
                for (int i = 0; i < Units.Count; i++)
                {
                    var ally = Units[i];
                    if (!ally.IsAlive || ally.Team != unit.Team) continue;
                    ally.Energy = SimMath.Clamp(ally.Energy + Config.CardOverflowEnergyBonus, 0f, ally.MaxEnergy);
                    AddEmotion(ally, Config.CardOverflowEmotionBonus);
                }
                Events.Emit(new SimEvent
                {
                    Timestamp = MatchTime,
                    Type = SimEventType.TeamBuffApplied,
                    Team = unit.Team,
                    SourceUnitId = unit.UnitId,
                    ToPos = unit.Position,
                    Message = $"手牌已满，空投转化为全队 +{Config.CardOverflowEnergyBonus:F0} 能量与 +{Config.CardOverflowEmotionBonus:F0} 情绪！"
                });
            }
        }

        public void ApplyTeamBuff(TeamSide team, TeamBuffType buff, string sourceLabel = "空投")
        {
            var cmd = GetCommands(team);
            string desc;
            if (buff == TeamBuffType.TeamOverload)
            {
                cmd.TeamOverloadTimer = Math.Max(cmd.TeamOverloadTimer, Config.TeamOverloadDuration);
                desc = $"技能低耗 / 输出 +{(Config.TeamOverloadDamageMultiplier - 1f) * 100f:F0}% ({Config.TeamOverloadDuration:F0}s)";
            }
            else if (buff == TeamBuffType.BattlefieldHaste)
            {
                cmd.TeamHasteTimer = Math.Max(cmd.TeamHasteTimer, Config.TeamHasteDuration);
                desc = $"移速 +{(Config.TeamHasteSpeedMultiplier - 1f) * 100f:F0}% / 情绪涨速提升 ({Config.TeamHasteDuration:F0}s)";
            }
            else
            {
                return;
            }

            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.TeamBuffApplied,
                Team = team,
                Value = (float)buff,
                Message = $"★ {sourceLabel}增幅【{TacticalCardCatalog.GetBuffName(buff)}】：{desc}"
            });
        }

        public bool TryPlayCard(TeamSide team, int cardInstanceId, SimVec3 worldPos, int targetUnitId = -1, int targetBarrierId = -1, int targetNodeId = -1)
        {
            var cmd = GetCommands(team);
            int foundIdx = -1;
            for (int i = 0; i < cmd.CardHand.Count; i++)
            {
                if (cmd.CardHand[i].InstanceId == cardInstanceId)
                {
                    foundIdx = i;
                    break;
                }
            }
            if (foundIdx < 0) return false;

            var card = cmd.CardHand[foundIdx];
            SimVec3 effectPos = worldPos;
            string detail;

            switch (card.Type)
            {
                case TacticalCardType.EmergencyBarrier:
                {
                    var slot = targetBarrierId >= 0 ? Graph.GetBarrier(targetBarrierId) : Graph.FindNearestAvailableBarrier(worldPos);
                    if (slot == null || slot.IsActive) return false;
                    slot.Activate(team, ownerUnitId: -100, Config.CardBarrierHp, Config.CardBarrierDuration);
                    effectPos = slot.Center;
                    detail = $"在 {slot.Name} 升起应急屏障 ({Config.CardBarrierDuration:F0}s)";
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.BarrierSpawned,
                        Team = team,
                        NodeOrSlotId = slot.BarrierId,
                        ToPos = slot.Center,
                        Message = $"[卡牌] 部署 {slot.Name}"
                    });
                    break;
                }

                case TacticalCardType.EmpGrenade:
                {
                    var node = targetNodeId >= 0 ? Graph.GetNode(targetNodeId) : null;
                    if (node != null) effectPos = node.Position;
                    int hitCount = 0;
                    for (int i = 0; i < Units.Count; i++)
                    {
                        var e = Units[i];
                        if (!e.IsAlive || e.Team == team) continue;
                        if (SimVec3.FlatDistance(e.Position, effectPos) <= Config.CardEmpRadius)
                        {
                            hitCount++;
                            e.Energy = Math.Max(4f, e.Energy - Config.CardEmpEnergyDrain);
                            e.EmpSilencedTimer = Math.Max(e.EmpSilencedTimer, Config.CardEmpSilenceDuration);
                            e.ArmorBreakMarkTimer = Math.Max(e.ArmorBreakMarkTimer, Config.CardEmpArmorBreakDuration);
                            e.IsSieged = false;
                            e.SiegeTimer = 0f;
                            e.LastCombatActivityTime = MatchTime;
                            e.NeedImmediateRethink = true;
                            Events.Emit(new SimEvent
                            {
                                Timestamp = MatchTime,
                                Type = SimEventType.ReasonBubble,
                                Team = e.Team,
                                SourceUnitId = e.UnitId,
                                ToPos = e.Position,
                                Message = "EMP 过载打断！"
                            });
                        }
                    }
                    detail = hitCount > 0 ? $"EMP 命中 {hitCount} 名敌军！" : "EMP 引爆（未命中敌军）";
                    break;
                }

                case TacticalCardType.SmokeScreen:
                {
                    var node = targetNodeId >= 0 ? Graph.GetNode(targetNodeId) : Graph.FindClosestNode(worldPos);
                    if (node == null) return false;
                    node.SmokeTimer = Math.Max(node.SmokeTimer, Config.CardSmokeDuration);
                    effectPos = node.Position;
                    detail = $"在 {node.Name} 展开烟幕 ({Config.CardSmokeDuration:F0}s)";
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.SmokeDeployed,
                        Team = team,
                        NodeOrSlotId = node.NodeId,
                        ToPos = node.Position,
                        Value = Config.CardSmokeDuration,
                        Message = $"[卡牌] {detail}"
                    });
                    break;
                }

                case TacticalCardType.EnergyBattery:
                {
                    UnitState ally = targetUnitId >= 0 ? GetUnit(targetUnitId) : null;
                    if (ally == null || !ally.IsAlive || ally.Team != team)
                    {
                        // Fallback: lowest-energy alive ally closest to drop point
                        float bestScore = float.PositiveInfinity;
                        for (int i = 0; i < Units.Count; i++)
                        {
                            var u = Units[i];
                            if (!u.IsAlive || u.Team != team) continue;
                            float s = SimVec3.FlatDistance(u.Position, worldPos) + u.EnergyPercent * 0.25f;
                            if (s < bestScore)
                            {
                                bestScore = s;
                                ally = u;
                            }
                        }
                    }
                    if (ally == null) return false;
                    ally.Energy = SimMath.Clamp(ally.Energy + Config.CardBatteryEnergyRestore, 0f, ally.MaxEnergy);
                    GrantShield(ally, Config.CardBatteryShield, Config.ShieldDefaultDuration);
                    ally.DisruptedAimTimer = 0f;
                    AddEmotion(ally, Config.CardBatteryEmotionBonus);
                    effectPos = ally.Position;
                    detail = $"为 {ally.Spec.DisplayName} 回复 +{Config.CardBatteryEnergyRestore:F0} 能量与护盾！";
                    Events.Emit(new SimEvent
                    {
                        Timestamp = MatchTime,
                        Type = SimEventType.ReasonBubble,
                        Team = team,
                        SourceUnitId = ally.UnitId,
                        ToPos = ally.Position,
                        Message = "收到能源补给！"
                    });
                    break;
                }

                default:
                    return false;
            }

            cmd.CardHand.RemoveAt(foundIdx);
            Events.Emit(new SimEvent
            {
                Timestamp = MatchTime,
                Type = SimEventType.CardPlayed,
                Team = team,
                NodeOrSlotId = (int)card.Type,
                TargetUnitId = targetUnitId,
                ToPos = effectPos,
                Value = (float)card.Type,
                Message = $"打出卡牌【{TacticalCardCatalog.GetCardName(card.Type)}】：{detail}"
            });

            RunAiDecisionPass();
            return true;
        }

        public void ApplyTeamTacticalConfig(
            TeamSide team,
            MainTactic mainTactic,
            FormationPreset formation,
            GroupRole groupARole,
            GroupRole groupBRole,
            int priorityTargetUnitId,
            int[] markingTargets,
            FormationRow[] rows,
            int[] groups)
        {
            var cmd = GetCommands(team);
            cmd.Formation = formation;
            cmd.SetGroupRole(0, groupARole);
            cmd.SetGroupRole(1, groupBRole);
            cmd.SetPriorityTarget(priorityTargetUnitId);

            if (markingTargets != null)
            {
                for (int i = 0; i < Math.Min(markingTargets.Length, cmd.MarkingTargets.Length); i++)
                {
                    cmd.MarkingTargets[i] = markingTargets[i];
                }
            }

            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (u.Team != team) continue;
                if (rows != null && u.SquadIndex >= 0 && u.SquadIndex < rows.Length)
                {
                    u.FormationRow = rows[u.SquadIndex];
                }
                if (groups != null && u.SquadIndex >= 0 && u.SquadIndex < groups.Length)
                {
                    u.TacticalGroupId = groups[u.SquadIndex] == 1 ? 1 : 0;
                }
                u.NeedImmediateRethink = true;
            }

            cmd.SetMainTactic(mainTactic);
            RunAiDecisionPass();
        }

        private void TickCoachCardsAndInspire(TeamCommandState cmd)
        {
            // Conservative AI Coach usage of Inspire & Cards (leaves skill-expression upside for human players)
            for (int i = 0; i < Units.Count; i++)
            {
                var u = Units[i];
                if (!u.IsAlive || u.Team != cmd.Team || !u.IsEmotionFull || u.IsInspired) continue;
                if (u.IsActivelyFighting(MatchTime, 2.5f) && (u.EnergyPercent < 68f || cmd.Tempo == TempoLevel.FullPush))
                {
                    TryInspireUnit(cmd.Team, u.UnitId);
                    break;
                }
            }

            if (cmd.CardHand.Count == 0) return;

            var card = cmd.CardHand[0];
            switch (card.Type)
            {
                case TacticalCardType.EnergyBattery:
                {
                    UnitState lowest = null;
                    float minE = 42f;
                    for (int i = 0; i < Units.Count; i++)
                    {
                        var u = Units[i];
                        if (u.IsAlive && u.Team == cmd.Team && u.EnergyPercent < minE)
                        {
                            minE = u.EnergyPercent;
                            lowest = u;
                        }
                    }
                    if (lowest != null) TryPlayCard(cmd.Team, card.InstanceId, lowest.Position, targetUnitId: lowest.UnitId);
                    break;
                }

                case TacticalCardType.EmpGrenade:
                {
                    for (int i = 0; i < Units.Count; i++)
                    {
                        var e = Units[i];
                        if (!e.IsAlive || e.Team == cmd.Team) continue;
                        int cluster = 0;
                        for (int j = 0; j < Units.Count; j++)
                        {
                            var o = Units[j];
                            if (o.IsAlive && o.Team != cmd.Team && SimVec3.FlatDistance(e.Position, o.Position) <= Config.CardEmpRadius * 0.8f)
                                cluster++;
                        }
                        if (cluster >= 2)
                        {
                            TryPlayCard(cmd.Team, card.InstanceId, e.Position);
                            break;
                        }
                    }
                    break;
                }

                case TacticalCardType.EmergencyBarrier:
                {
                    for (int i = 0; i < Graph.Barriers.Count; i++)
                    {
                        var b = Graph.Barriers[i];
                        if (b.IsActive) continue;
                        int enemiesNear = 0;
                        for (int j = 0; j < Units.Count; j++)
                        {
                            var e = Units[j];
                            if (e.IsAlive && e.Team != cmd.Team && SimVec3.FlatDistance(e.Position, b.Center) <= 13f)
                                enemiesNear++;
                        }
                        if (enemiesNear >= 2)
                        {
                            TryPlayCard(cmd.Team, card.InstanceId, b.Center, targetBarrierId: b.BarrierId);
                            break;
                        }
                    }
                    break;
                }

                case TacticalCardType.SmokeScreen:
                {
                    for (int i = 0; i < Units.Count; i++)
                    {
                        var u = Units[i];
                        if (u.IsAlive && u.Team == cmd.Team && u.EnergyPercent < 42f && u.IsInCombat(MatchTime))
                        {
                            TryPlayCard(cmd.Team, card.InstanceId, u.Position, targetNodeId: u.CurrentNodeId);
                            break;
                        }
                    }
                    break;
                }
            }
        }
    }
}
