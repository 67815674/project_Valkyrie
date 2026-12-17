using System;
using System.Collections.Generic;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Units;

namespace Valkyrie.Simulation.AI
{
    public enum PlaybookPhase
    {
        Inactive = 0,
        Setup = 1,        // 落位（诱饵前探，伏兵隐蔽蓄能）
        Pull = 2,         // 诱敌（诱饵将敌军拉向击杀区）
        Spring = 3,       // 收口 / 斩首窗口
        FallbackPush = 4, // 对方未上钩，转为常规压进
        Cooldown = 5      // 剧本冷却
    }

    /// <summary>
    /// Team-level tactical choreography director (D-006).
    /// Orchestrates deterministic 3-stage LureAndAmbush and FocusedAssassination plays on top of the node graph
    /// so AI visibly executes coordinated encircles and pick-offs without brittle emergent hacks.
    /// </summary>
    public sealed class SquadPlaybookDirector
    {
        private PlaybookPhase _phase = PlaybookPhase.Inactive;
        private float _phaseTimer;
        private int _killZoneNodeId = -1;
        private int _baitNodeId = -1;
        private int _targetUnitId = -1;
        private MainTactic _lastTactic = MainTactic.BalancedSkirmish;
        private StrategicFocus _lastFocus = StrategicFocus.FocusA;

        public PlaybookPhase Phase => _phase;

        public void Reset(TeamCommandState cmd, IReadOnlyList<UnitState> allUnits)
        {
            _phase = PlaybookPhase.Inactive;
            _phaseTimer = 0f;
            _killZoneNodeId = -1;
            _baitNodeId = -1;
            _targetUnitId = -1;
            ClearUnitRoles(cmd.Team, allUnits);
            SyncToCommand(cmd);
        }

        public void Tick(
            float dt,
            float now,
            TeamCommandState cmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            SimEventBus events)
        {
            if (cmd.PlaybookResetRequested || cmd.MainTactic != _lastTactic)
            {
                cmd.PlaybookResetRequested = false;
                _lastTactic = cmd.MainTactic;
                _lastFocus = cmd.Focus;
                Reset(cmd, allUnits);
            }

            if (cmd.Tempo == TempoLevel.EmergencyRetreat)
            {
                if (_phase != PlaybookPhase.Inactive)
                {
                    ClearUnitRoles(cmd.Team, allUnits);
                    _phase = PlaybookPhase.Inactive;
                    _phaseTimer = 0f;
                }
                cmd.PlaybookStatusLabel = "撤退中";
                SyncToCommand(cmd);
                return;
            }

            switch (cmd.MainTactic)
            {
                case MainTactic.BalancedSkirmish:
                    ClearUnitRoles(cmd.Team, allUnits);
                    _phase = PlaybookPhase.Inactive;
                    cmd.PlaybookStatusLabel = "常规拉锯";
                    SyncToCommand(cmd);
                    break;

                case MainTactic.LureAndAmbush:
                    TickLureAndAmbush(dt, now, cmd, graph, allUnits, config, events);
                    break;

                case MainTactic.FocusedAssassination:
                    TickFocusedAssassination(dt, now, cmd, graph, allUnits, config, events);
                    break;
            }
        }

        private void TickLureAndAmbush(
            float dt,
            float now,
            TeamCommandState cmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            SimEventBus events)
        {
            // Re-anchor cleanly if player switches strategic focus between A and B during Setup
            if (_phase == PlaybookPhase.Setup && cmd.Focus != _lastFocus)
            {
                _lastFocus = cmd.Focus;
                ComputeAmbushNodes(cmd.Team, cmd.Focus, out _baitNodeId, out _killZoneNodeId);
            }
            _lastFocus = cmd.Focus;

            int aliveCount = CountAliveReady(cmd.Team, allUnits);
            if (aliveCount < 3 && _phase != PlaybookPhase.Spring && _phase != PlaybookPhase.Cooldown)
            {
                // Not enough alive teammates to run an encircle cleanly
                ClearUnitRoles(cmd.Team, allUnits);
                _phase = PlaybookPhase.FallbackPush;
                cmd.PlaybookStatusLabel = "诱敌·兵力不足转压进";
                SyncToCommand(cmd);
                return;
            }

            _phaseTimer += dt;

            switch (_phase)
            {
                case PlaybookPhase.Inactive:
                {
                    ComputeAmbushNodes(cmd.Team, cmd.Focus, out _baitNodeId, out _killZoneNodeId);
                    _phase = PlaybookPhase.Setup;
                    _phaseTimer = 0f;
                    AssignAmbushRoles(cmd, allUnits, holdFlankerFire: true);
                    EmitPhaseEvent(now, cmd.Team, events, graph, _killZoneNodeId, "【诱敌包围】诱饵前探，伏兵侧翼落位！");
                    break;
                }

                case PlaybookPhase.Setup:
                {
                    AssignAmbushRoles(cmd, allUnits, holdFlankerFire: true);
                    bool baitInPlace = IsAnyBaitReadyOrEngaged(cmd.Team, _baitNodeId, allUnits, now);
                    if (baitInPlace || _phaseTimer >= config.AmbushSetupTimeout)
                    {
                        _phase = PlaybookPhase.Pull;
                        _phaseTimer = 0f;
                        FlagTeamRethink(cmd.Team, allUnits);
                        EmitPhaseEvent(now, cmd.Team, events, graph, _baitNodeId, "【诱敌包围】诱饵拉扯敌军进入伏击圈！");
                    }
                    break;
                }

                case PlaybookPhase.Pull:
                {
                    AssignAmbushRoles(cmd, allUnits, holdFlankerFire: true);
                    var killNode = graph.GetNode(_killZoneNodeId);
                    var trapEnemies = killNode != null
                        ? FindEnemiesInTrap(cmd.Team, killNode.Position, _killZoneNodeId, 20f, allUnits)
                        : null;
                    int trapCount = trapEnemies != null ? trapEnemies.Count : 0;
                    bool baitLow = IsAnyBaitBelowEnergy(cmd.Team, config.AmbushBaitRetreatEnergyPct, allUnits);

                    if (trapCount >= 2 || (trapCount >= 1 && (baitLow || _phaseTimer >= 4.0f)))
                    {
                        TriggerAmbushSpring(now, cmd, graph, allUnits, trapEnemies, config, events);
                    }
                    else if (_phaseTimer >= config.AmbushPullTimeout)
                    {
                        _phase = PlaybookPhase.FallbackPush;
                        _phaseTimer = 0f;
                        ClearUnitRoles(cmd.Team, allUnits);
                        FlagTeamRethink(cmd.Team, allUnits);
                        EmitPhaseEvent(now, cmd.Team, events, graph, _baitNodeId, "【诱敌包围】敌方未上钩，转为正面施压！");
                    }
                    break;
                }

                case PlaybookPhase.Spring:
                {
                    AssignAmbushRoles(cmd, allUnits, holdFlankerFire: false);
                    if (_phaseTimer >= config.AmbushSpringDuration)
                    {
                        _phase = PlaybookPhase.Cooldown;
                        _phaseTimer = 0f;
                        _targetUnitId = -1;
                        ClearUnitRoles(cmd.Team, allUnits);
                    }
                    break;
                }

                case PlaybookPhase.FallbackPush:
                {
                    ClearUnitRoles(cmd.Team, allUnits);
                    if (_phaseTimer >= config.AmbushFallbackPushDuration)
                    {
                        _phase = PlaybookPhase.Inactive;
                        _phaseTimer = 0f;
                    }
                    break;
                }

                case PlaybookPhase.Cooldown:
                {
                    ClearUnitRoles(cmd.Team, allUnits);
                    if (_phaseTimer >= config.AmbushCooldown)
                    {
                        _phase = PlaybookPhase.Inactive;
                        _phaseTimer = 0f;
                    }
                    break;
                }
            }

            switch (_phase)
            {
                case PlaybookPhase.Setup:
                    cmd.PlaybookStatusLabel = "诱敌包围 · 落位中";
                    break;
                case PlaybookPhase.Pull:
                    cmd.PlaybookStatusLabel = $"诱敌包围 · 诱敌中 ({Math.Max(0f, config.AmbushPullTimeout - _phaseTimer):F0}s)";
                    break;
                case PlaybookPhase.Spring:
                    cmd.PlaybookStatusLabel = $"★ 诱敌收口包夹 ({Math.Max(0f, config.AmbushSpringDuration - _phaseTimer):F1}s)";
                    break;
                case PlaybookPhase.FallbackPush:
                    cmd.PlaybookStatusLabel = "诱敌包围 · 转正面压进";
                    break;
                case PlaybookPhase.Cooldown:
                    cmd.PlaybookStatusLabel = $"诱敌包围 · 重整 ({Math.Max(0f, config.AmbushCooldown - _phaseTimer):F0}s)";
                    break;
                default:
                    cmd.PlaybookStatusLabel = "诱敌包围";
                    break;
            }
            SyncToCommand(cmd);
        }

        private void TriggerAmbushSpring(
            float now,
            TeamCommandState cmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            List<UnitState> trapEnemies,
            SimBalanceConfig config,
            SimEventBus events)
        {
            _phase = PlaybookPhase.Spring;
            _phaseTimer = 0f;

            UnitState primary = null;
            float bestPriority = -1f;
            for (int i = 0; i < trapEnemies.Count; i++)
            {
                var e = trapEnemies[i];
                e.AmbushExposedTimer = Math.Max(e.AmbushExposedTimer, config.AmbushExposedDuration);
                float p = (100f - e.EnergyPercent) + (e.UnitId == cmd.PriorityTargetUnitId ? 80f : 0f)
                    + (1f - e.Spec.ArmorMitigation) * 40f;
                if (p > bestPriority)
                {
                    bestPriority = p;
                    primary = e;
                }
            }

            _targetUnitId = primary != null ? primary.UnitId : -1;
            if (_targetUnitId >= 0)
            {
                cmd.TriggerSynergyWindow(_targetUnitId, config);
            }

            AssignAmbushRoles(cmd, allUnits, holdFlankerFire: false);
            FlagTeamRethink(cmd.Team, allUnits);

            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (!u.IsAlive || u.Team != cmd.Team) continue;
                if (u.ActivePlaybookRole == PlaybookRole.Flanker)
                {
                    events.Emit(new SimEvent
                    {
                        Timestamp = now,
                        Type = SimEventType.ReasonBubble,
                        Team = cmd.Team,
                        SourceUnitId = u.UnitId,
                        ToPos = u.Position,
                        Message = "收口包夹！"
                    });
                }
                else if (u.ActivePlaybookRole == PlaybookRole.Bait)
                {
                    events.Emit(new SimEvent
                    {
                        Timestamp = now,
                        Type = SimEventType.ReasonBubble,
                        Team = cmd.Team,
                        SourceUnitId = u.UnitId,
                        ToPos = u.Position,
                        Message = "诱敌成功，反打！"
                    });
                }
            }

            string targetName = primary != null ? primary.Spec.DisplayName : "敌军";
            EmitPhaseEvent(now, cmd.Team, events, graph, _killZoneNodeId,
                $"★【诱敌收口】包围 {trapEnemies.Count} 名敌军，集火 {targetName}！");
        }

        private void TickFocusedAssassination(
            float dt,
            float now,
            TeamCommandState cmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            SimEventBus events)
        {
            _phaseTimer += dt;
            UnitState target = ResolveAssassinationTarget(cmd, graph, allUnits);

            switch (_phase)
            {
                case PlaybookPhase.Inactive:
                case PlaybookPhase.Setup:
                {
                    _phase = PlaybookPhase.Setup;
                    _targetUnitId = target != null ? target.UnitId : -1;
                    _killZoneNodeId = target != null ? target.CurrentNodeId : -1;
                    AssignAssassinRoles(cmd.Team, allUnits, active: true);

                    if (target != null && CountAlliesReadyToStrike(cmd.Team, target, graph, allUnits) >= 2)
                    {
                        _phase = PlaybookPhase.Spring;
                        _phaseTimer = 0f;
                        target.ArmorBreakMarkTimer = Math.Max(target.ArmorBreakMarkTimer, 3.5f);
                        cmd.TriggerSynergyWindow(target.UnitId, config);
                        FlagTeamRethink(cmd.Team, allUnits);
                        EmitPhaseEvent(now, cmd.Team, events, graph, target.CurrentNodeId,
                            $"★【重点击杀】全队同步锁死 {target.Spec.DisplayName}！");
                    }
                    break;
                }

                case PlaybookPhase.Spring:
                {
                    if (target == null || !target.IsAlive || target.UnitId != _targetUnitId || _phaseTimer >= config.FocusKillWindowDuration)
                    {
                        _phase = PlaybookPhase.Cooldown;
                        _phaseTimer = 0f;
                        ClearUnitRoles(cmd.Team, allUnits);
                    }
                    else
                    {
                        _killZoneNodeId = target.CurrentNodeId;
                    }
                    break;
                }

                case PlaybookPhase.Cooldown:
                {
                    ClearUnitRoles(cmd.Team, allUnits);
                    if (_phaseTimer >= config.FocusKillCooldown)
                    {
                        _phase = PlaybookPhase.Setup;
                        _phaseTimer = 0f;
                    }
                    break;
                }

                default:
                    _phase = PlaybookPhase.Setup;
                    _phaseTimer = 0f;
                    break;
            }

            string tName = target != null ? target.Spec.DisplayName : "搜寻目标";
            if (_phase == PlaybookPhase.Spring)
            {
                cmd.PlaybookStatusLabel = $"★ 重点击杀:{tName} ({Math.Max(0f, config.FocusKillWindowDuration - _phaseTimer):F1}s)";
            }
            else if (_phase == PlaybookPhase.Cooldown)
            {
                cmd.PlaybookStatusLabel = $"重点击杀 · 蓄能 ({Math.Max(0f, config.FocusKillCooldown - _phaseTimer):F0}s)";
            }
            else
            {
                cmd.PlaybookStatusLabel = $"重点击杀 · 锁定 {tName}";
            }
            SyncToCommand(cmd);
        }

        private void SyncToCommand(TeamCommandState cmd)
        {
            cmd.ActivePlaybookPhase = (int)_phase;
            cmd.PlaybookKillZoneNodeId = _killZoneNodeId;
            cmd.PlaybookBaitNodeId = _baitNodeId;
            cmd.PlaybookTargetUnitId = _targetUnitId;
            cmd.PlaybookPhaseTimer = _phaseTimer;
        }

        public static void ComputeAmbushNodes(TeamSide team, StrategicFocus focus, out int baitNodeId, out int killZoneNodeId)
        {
            bool useB = focus == StrategicFocus.FocusB;
            if (team == TeamSide.Attacker)
            {
                baitNodeId = useB ? GreyboxSector01MapFactory.NodeCaptureB : GreyboxSector01MapFactory.NodeCaptureA;
                killZoneNodeId = useB ? GreyboxSector01MapFactory.NodeChokeB : GreyboxSector01MapFactory.NodeChokeA;
            }
            else
            {
                baitNodeId = useB ? GreyboxSector01MapFactory.NodeChokeB : GreyboxSector01MapFactory.NodeChokeA;
                killZoneNodeId = useB ? GreyboxSector01MapFactory.NodeCaptureB : GreyboxSector01MapFactory.NodeCaptureA;
            }
        }

        public static int PickFlankStagingNode(UnitState unit, TeamCommandState cmd)
        {
            bool useB = cmd.Focus == StrategicFocus.FocusB;
            if (cmd.Team == TeamSide.Attacker)
            {
                if (unit.SquadIndex % 2 == 0)
                {
                    return useB ? GreyboxSector01MapFactory.NodeFlankEast : GreyboxSector01MapFactory.NodeFlankWest;
                }
                return GreyboxSector01MapFactory.NodeMidBuffer;
            }
            else
            {
                if (unit.Spec.CanLeapHighGround || unit.FormationRow == FormationRow.Back)
                {
                    return useB ? GreyboxSector01MapFactory.NodeHighGroundB : GreyboxSector01MapFactory.NodeHighGroundA;
                }
                return GreyboxSector01MapFactory.NodeAirdropCenter;
            }
        }

        private static void AssignAmbushRoles(TeamCommandState cmd, IReadOnlyList<UnitState> allUnits, bool holdFlankerFire)
        {
            int baitCount = 0;
            UnitState fallbackBait = null;
            float bestBaitScore = -1f;

            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.Team != cmd.Team) continue;
                u.ActivePlaybookRole = PlaybookRole.None;
                u.SuppressFireForAmbush = false;
                if (!u.IsAlive || u.WasRetreatingToRepair || u.GetActiveStanceSpec().IsDetached) continue;

                var role = cmd.GetGroupRole(u.TacticalGroupId);
                if (role == GroupRole.LureBait && baitCount < 2)
                {
                    u.ActivePlaybookRole = PlaybookRole.Bait;
                    baitCount++;
                }
                else
                {
                    float s = u.Spec.MoveSpeed * 2f + (u.FormationRow == FormationRow.Front ? 10f : 0f) + u.EnergyPercent * 0.2f;
                    if (role == GroupRole.FlankAmbush) s -= 12f;
                    if (s > bestBaitScore)
                    {
                        bestBaitScore = s;
                        fallbackBait = u;
                    }
                }
            }

            if (baitCount == 0 && fallbackBait != null)
            {
                fallbackBait.ActivePlaybookRole = PlaybookRole.Bait;
                baitCount = 1;
            }

            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (!u.IsAlive || u.Team != cmd.Team || u.WasRetreatingToRepair || u.GetActiveStanceSpec().IsDetached) continue;
                if (u.ActivePlaybookRole == PlaybookRole.Bait) continue;
                var role = cmd.GetGroupRole(u.TacticalGroupId);
                if (role == GroupRole.ObjectiveRoam) continue;

                u.ActivePlaybookRole = PlaybookRole.Flanker;
                u.SuppressFireForAmbush = holdFlankerFire;
            }
        }

        private static void AssignAssassinRoles(TeamSide team, IReadOnlyList<UnitState> allUnits, bool active)
        {
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.Team != team) continue;
                u.SuppressFireForAmbush = false;
                u.ActivePlaybookRole = (active && u.IsAlive && !u.WasRetreatingToRepair)
                    ? PlaybookRole.Assassin
                    : PlaybookRole.None;
            }
        }

        private static void ClearUnitRoles(TeamSide team, IReadOnlyList<UnitState> allUnits)
        {
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.Team != team) continue;
                u.ActivePlaybookRole = PlaybookRole.None;
                u.SuppressFireForAmbush = false;
            }
        }

        private static UnitState ResolveAssassinationTarget(TeamCommandState cmd, TacticalGraph graph, IReadOnlyList<UnitState> allUnits)
        {
            if (cmd.PriorityTargetUnitId >= 0)
            {
                for (int i = 0; i < allUnits.Count; i++)
                {
                    var u = allUnits[i];
                    if (u.UnitId == cmd.PriorityTargetUnitId && u.IsAlive && u.Team != cmd.Team)
                    {
                        var n = graph.GetNode(u.CurrentNodeId);
                        if (n == null || n.Type != NodeType.RepairStation) return u;
                    }
                }
            }

            UnitState best = null;
            float bestScore = -1f;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var e = allUnits[i];
                if (!e.IsAlive || e.Team == cmd.Team) continue;
                var n = graph.GetNode(e.CurrentNodeId);
                if (n != null && n.Type == NodeType.RepairStation) continue;
                float s = (100f - e.EnergyPercent) * 0.6f + (1f - e.Spec.ArmorMitigation) * 50f;
                if (e.Spec.Direction == DesignDirection.Support || e.Spec.Direction == DesignDirection.Commander) s += 26f;
                if (s > bestScore)
                {
                    bestScore = s;
                    best = e;
                }
            }
            return best;
        }

        private static int CountAlliesReadyToStrike(TeamSide team, UnitState target, TacticalGraph graph, IReadOnlyList<UnitState> allUnits)
        {
            int c = 0;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var a = allUnits[i];
                if (!a.IsAlive || a.Team != team || a.WasRetreatingToRepair) continue;
                float dist = SimVec3.Distance(a.Position, target.Position);
                if ((dist <= a.Spec.MaxRange + 6f && graph.HasLineOfSight(a.CurrentNodeId, target.CurrentNodeId))
                    || (a.Spec.PrefersMeleeEngagement && dist <= 24f && graph.HasDirectUnblockedPath(a.CurrentNodeId, target.CurrentNodeId, a.Spec.CanLeapHighGround)))
                {
                    c++;
                }
            }
            return c;
        }

        private static bool IsAnyBaitReadyOrEngaged(TeamSide team, int baitNodeId, IReadOnlyList<UnitState> allUnits, float now)
        {
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (!u.IsAlive || u.Team != team || u.ActivePlaybookRole != PlaybookRole.Bait) continue;
                if (u.CurrentNodeId == baitNodeId || u.IsActivelyFighting(now, 2.5f)) return true;
            }
            return false;
        }

        private static bool IsAnyBaitBelowEnergy(TeamSide team, float thresholdPct, IReadOnlyList<UnitState> allUnits)
        {
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.IsAlive && u.Team == team && u.ActivePlaybookRole == PlaybookRole.Bait && u.EnergyPercent <= thresholdPct)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<UnitState> FindEnemiesInTrap(TeamSide myTeam, SimVec3 center, int killNodeId, float radius, IReadOnlyList<UnitState> allUnits)
        {
            var list = new List<UnitState>(5);
            for (int i = 0; i < allUnits.Count; i++)
            {
                var e = allUnits[i];
                if (!e.IsAlive || e.Team == myTeam) continue;
                if (e.CurrentNodeId == killNodeId || SimVec3.FlatDistance(e.Position, center) <= radius)
                {
                    list.Add(e);
                }
            }
            return list;
        }

        private static int CountAliveReady(TeamSide team, IReadOnlyList<UnitState> allUnits)
        {
            int c = 0;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.IsAlive && u.Team == team && !u.WasRetreatingToRepair) c++;
            }
            return c;
        }

        private static void FlagTeamRethink(TeamSide team, IReadOnlyList<UnitState> allUnits)
        {
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.IsAlive && u.Team == team) u.NeedImmediateRethink = true;
            }
        }

        private static void EmitPhaseEvent(float now, TeamSide team, SimEventBus events, TacticalGraph graph, int nodeId, string msg)
        {
            var node = graph.GetNode(nodeId);
            events.Emit(new SimEvent
            {
                Timestamp = now,
                Type = SimEventType.PlaybookPhaseChanged,
                Team = team,
                NodeOrSlotId = nodeId,
                ToPos = node != null ? node.Position : SimVec3.Zero,
                Message = msg
            });
        }
    }
}
