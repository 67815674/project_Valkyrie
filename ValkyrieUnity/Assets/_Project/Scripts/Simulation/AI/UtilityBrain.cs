using System;
using System.Collections.Generic;
using Valkyrie.Simulation.Combat;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Units;

namespace Valkyrie.Simulation.AI
{
    public enum ActionKind
    {
        HoldAndEngage = 0,
        MoveToNode = 1,
        RetreatToRepair = 2,
        PursueAirdrop = 3,
        DeliverAirdrop = 4,
        CastSkill = 5,
        AttackBarrier = 6,
        CloseInForMelee = 7,
        EvadeAndSeekCover = 8
    }

    public struct UtilityDecision
    {
        public ActionKind Kind;
        public int TargetNodeId;
        public int TargetUnitId;
        public int SkillIndex;
        public int BarrierSlotId;
        public float Score;
        public string Label;
        public string ReasonBubble;
    }

    /// <summary>
    /// Utility AI evaluator implementing GDD §6.1 & Decision D-004:
    /// - Decisive low-energy safe retreat (outweighs objective/firefight greed)
    /// - Active threat avoidance & lateral jet-dodge under focus fire / melee dive
    /// - Dedicated CloseInForMelee evaluation so Assault & Skirmisher engage in real melee brawls
    /// </summary>
    public static class UtilityBrain
    {
        public static UtilityDecision Decide(
            UnitState unit,
            EffectiveDirective directive,
            TeamCommandState teamCmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            AirdropState airdrop,
            SimBalanceConfig config,
            DeterministicRng rng,
            float now)
        {
            var stance = unit.GetActiveStanceSpec();
            var best = new UtilityDecision
            {
                Kind = ActionKind.HoldAndEngage,
                TargetNodeId = unit.CurrentNodeId,
                TargetUnitId = -1,
                SkillIndex = -1,
                BarrierSlotId = -1,
                Score = -9999f,
                Label = "警戒"
            };

            void Consider(UtilityDecision candidate)
            {
                // Keep hysteresis only for non-emergency actions so survival/evasion reacts instantly (D-004)
                bool isSurvival = candidate.Kind == ActionKind.RetreatToRepair || candidate.Kind == ActionKind.EvadeAndSeekCover;
                int targetKey = candidate.Kind == ActionKind.MoveToNode ? candidate.TargetNodeId
                    : candidate.Kind == ActionKind.CastSkill ? candidate.SkillIndex
                    : candidate.TargetUnitId;
                if (!isSurvival && (int)candidate.Kind == unit.LastActionKind && targetKey == unit.LastActionTargetId)
                {
                    candidate.Score += config.ActionStickinessBonus;
                }

                if (candidate.Score > best.Score)
                {
                    best = candidate;
                }
            }

            // 1. Forced Emergency Retreat (Priority 1)
            if (directive.ForceRetreatToRepair)
            {
                if (directive.AllowHighCostSkills)
                {
                    ConsiderSkillCandidates(unit, directive, teamCmd, graph, allUnits, config, now, Consider, retreatCoverBonus: 55f);
                }

                var repairNode = graph.FindNodeByType(NodeType.RepairStation, unit.Team);
                int repairId = repairNode != null ? repairNode.NodeId : unit.CurrentNodeId;
                Consider(new UtilityDecision
                {
                    Kind = ActionKind.RetreatToRepair,
                    TargetNodeId = repairId,
                    TargetUnitId = -1,
                    Score = 240f,
                    Label = "紧急撤退回补"
                });
                return best;
            }

            // 2. Delivering carried airdrop to low-energy ally (GDD §3.2)
            if (unit.CarriedAirdrop != AirdropItemType.None && unit.EnergyPercent > 24f)
            {
                var needy = AirdropSystem.FindNeedyAllyForDelivery(unit, allUnits);
                if (needy != null)
                {
                    Consider(new UtilityDecision
                    {
                        Kind = ActionKind.DeliverAirdrop,
                        TargetNodeId = needy.CurrentNodeId,
                        TargetUnitId = needy.UnitId,
                        Score = 152f,
                        Label = $"运送空投→{needy.Spec.DisplayName}"
                    });
                }
            }

            // 3. Safe Retreat to Repair Station (D-004: decisively outweighs normal shooting/capping when below caution!)
            var homeRepair = graph.FindNodeByType(NodeType.RepairStation, unit.Team);
            if (homeRepair != null)
            {
                float cautionDeficit = directive.EffectiveCautionThreshold - unit.EnergyPercent;
                float resumeTarget = teamCmd.Tempo == TempoLevel.FullPush ? 55f : config.RetreatResumeEnergyTarget;
                bool continueRetreat = unit.WasRetreatingToRepair && unit.EnergyPercent < resumeTarget;
                bool criticalLow = unit.EnergyPercent <= 22f;

                if (cautionDeficit > 0f || continueRetreat || criticalLow)
                {
                    float retreatScore = 132f + Math.Max(0f, cautionDeficit) * 3.2f
                        + unit.RecentDamageTaken * 1.8f
                        + unit.IncomingAttackersCount * 14f;

                    if (continueRetreat) retreatScore += 28f;
                    if (criticalLow) retreatScore += 42f;
                    if (unit.Personality == PersonalityTag.Cautious) retreatScore += 16f;
                    if (unit.Personality == PersonalityTag.Steady) retreatScore += 10f;
                    if (unit.Personality == PersonalityTag.Aggressive && !criticalLow) retreatScore -= 14f;
                    if (unit.ActiveStance == StanceSlot.ConserveEnergy) retreatScore += 24f;
                    if (teamCmd.Tempo == TempoLevel.ProbeRegroup) retreatScore += 20f;
                    if (teamCmd.Tempo == TempoLevel.FullPush && !criticalLow) retreatScore -= 24f;

                    Consider(new UtilityDecision
                    {
                        Kind = ActionKind.RetreatToRepair,
                        TargetNodeId = homeRepair.NodeId,
                        Score = retreatScore,
                        Label = "残能安全撤退",
                        ReasonBubble = unit.CurrentNodeId != homeRepair.NodeId && !unit.WasRetreatingToRepair ? "低能脱离撤退！" : null
                    });
                }
            }

            // 4. Active Threat Avoidance & Lateral Jet-Dodge (D-004: avoid taking lethal focus fire for an objective!)
            UnitState closestEnemy = FindNearestAliveEnemy(unit, allUnits, out float closestEnemyDist);
            bool rangedKitingThreat = !unit.Spec.PrefersMeleeEngagement && closestEnemy != null && closestEnemyDist < 9.5f;
            bool underFocusFire = unit.RecentDamageTaken >= 10f || unit.IncomingAttackersCount >= 2;
            bool canDodgeNow = unit.DodgeCooldown <= 0f && !unit.IsSieged && !unit.IsLeaping && unit.Energy > config.JetDodgeEnergyCost + 8f;

            if (canDodgeNow && (underFocusFire || rangedKitingThreat))
            {
                float evadeScore = 114f + unit.RecentDamageTaken * 1.9f + unit.IncomingAttackersCount * 12f;
                if (rangedKitingThreat) evadeScore += 24f; // Fragile Support/Commander kites away from melee divers
                if (unit.Personality == PersonalityTag.Cautious) evadeScore += 14f;
                if (unit.ActiveStance == StanceSlot.ConserveEnergy) evadeScore += 14f;
                if (unit.EnergyPercent < 55f) evadeScore += 18f;

                int safeFallbackNode = rangedKitingThreat
                    ? PickSaferKiteNode(unit, closestEnemy, graph, allUnits)
                    : unit.CurrentNodeId;

                Consider(new UtilityDecision
                {
                    Kind = ActionKind.EvadeAndSeekCover,
                    TargetNodeId = safeFallbackNode,
                    TargetUnitId = closestEnemy != null ? closestEnemy.UnitId : -1,
                    Score = evadeScore,
                    Label = rangedKitingThreat ? "拉扯规避贴脸" : "侧向喷射闪避",
                    ReasonBubble = rangedKitingThreat ? "规避近战拉扯！" : "侧向喷射规避！"
                });
            }

            // 5. Pursue Airdrop if Warning or Available (reduced when under threat or low energy)
            if (airdrop.IsWarningOrAvailable)
            {
                float dropScore = 44f + stance.AirdropBias;
                if (teamCmd.AirdropPriorityActive) dropScore += 44f;
                if (unit.Spec.CanCarryAirdrop) dropScore += 18f;
                if (airdrop.Phase == AirdropPhase.Available) dropScore += 14f;
                if (unit.IsBelowCaution || unit.EnergyPercent < 42f) dropScore -= 45f;
                if (underFocusFire) dropScore -= 25f;

                Consider(new UtilityDecision
                {
                    Kind = ActionKind.PursueAirdrop,
                    TargetNodeId = airdrop.NodeId,
                    Score = dropScore,
                    Label = "争夺空投"
                });
            }

            // 6. Close In For Melee Combat (D-004: Assault & Skirmisher dive into melee slash range!)
            if (unit.Spec.HasMeleeAttack && !unit.IsSieged)
            {
                UnitState meleeTarget = SelectBestMeleeTarget(unit, directive, teamCmd, graph, allUnits, out float meleeScore);
                if (meleeTarget != null)
                {
                    Consider(new UtilityDecision
                    {
                        Kind = ActionKind.CloseInForMelee,
                        TargetNodeId = meleeTarget.CurrentNodeId,
                        TargetUnitId = meleeTarget.UnitId,
                        Score = meleeScore,
                        Label = $"近战突击:{meleeTarget.Spec.DisplayName}",
                        ReasonBubble = !unit.IsClosingForMelee && SimVec3.Distance(unit.Position, meleeTarget.Position) > unit.Spec.MeleeRange + 2f
                            ? "喷射贴身近战！"
                            : null
                    });
                }
            }

            // 7. Ranged Engagement (Hold & Engage with active combat micro-strafe)
            UnitState bestTarget = SelectBestEnemyTarget(unit, directive, teamCmd, graph, allUnits, out float bestTargetScore, out bool triggeredAggressiveChase, rng);
            if (bestTarget != null)
            {
                Consider(new UtilityDecision
                {
                    Kind = ActionKind.HoldAndEngage,
                    TargetNodeId = unit.CurrentNodeId,
                    TargetUnitId = bestTarget.UnitId,
                    Score = bestTargetScore,
                    Label = $"交火:{bestTarget.Spec.DisplayName}",
                    ReasonBubble = triggeredAggressiveChase ? "好战强追残能！" : null
                });
            }

            // 8. Attack Blocking Enemy Barrier
            var blockingBarrier = FindRelevantEnemyBarrier(unit, directive.PreferredObjectiveNodeId, graph);
            if (blockingBarrier != null)
            {
                float distToBarrier = SimVec3.Distance(unit.Position, blockingBarrier.Center);
                if (distToBarrier <= unit.Spec.MaxRange + 4f)
                {
                    float barrierAttackScore = 62f + (teamCmd.Tempo == TempoLevel.FullPush ? 22f : 0f);
                    Consider(new UtilityDecision
                    {
                        Kind = ActionKind.AttackBarrier,
                        TargetNodeId = unit.CurrentNodeId,
                        BarrierSlotId = blockingBarrier.BarrierId,
                        Score = barrierAttackScore,
                        Label = "拆解敌方屏障"
                    });
                }
            }

            // 9. Autonomous Active Skills (GDD §6.1)
            ConsiderSkillCandidates(unit, directive, teamCmd, graph, allUnits, config, now, Consider, retreatCoverBonus: 0f);

            // 10. Tactical Node Repositioning (danger-aware so units don't blindly walk into lethal outnumbered ambushes)
            ConsiderMovementCandidates(unit, directive, teamCmd, graph, allUnits, bestTarget, Consider);

            return best;
        }

        private static UnitState SelectBestMeleeTarget(
            UnitState unit,
            EffectiveDirective directive,
            TeamCommandState teamCmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            out float bestScore)
        {
            bestScore = -9999f;
            UnitState best = null;
            var stance = unit.GetActiveStanceSpec();

            // ProbeRegroup holds frontline melee units from suicidally diving across choke unless detached
            if (directive.HoldOutsideChoke && !directive.IsOperatingIndependently) return null;
            if (unit.EnergyPercent < directive.EffectiveCautionThreshold + 6f) return null;

            float maxChaseDist = unit.Spec.PrefersMeleeEngagement ? 28f : unit.Spec.MeleeRange + 1.5f;

            for (int i = 0; i < allUnits.Count; i++)
            {
                var enemy = allUnits[i];
                if (!enemy.IsAlive || enemy.Team == unit.Team) continue;

                float dist = SimVec3.Distance(unit.Position, enemy.Position);
                if (dist > maxChaseDist) continue;
                // Don't chase into enemy spawn repair pad
                var eNode = graph.GetNode(enemy.CurrentNodeId);
                if (eNode != null && eNode.Type == NodeType.RepairStation) continue;
                // Check elevation reachability
                if (Math.Abs(enemy.Position.Y - unit.Position.Y) > 2.2f && !unit.Spec.CanLeapHighGround) continue;

                float score = unit.Spec.PrefersMeleeEngagement ? 84f : 56f;
                score += stance.MeleeBias;
                score -= dist * 1.15f;

                // Already in melee range = strong incentive to finish melee exchange
                if (dist <= unit.Spec.MeleeRange + 1.2f) score += 26f;

                // Mechanic-aware melee target preference:
                // Assault loves meleeing evasive Skirmishers & frontline; Skirmisher loves diving fragile Support/Commander
                if (unit.Spec.MeleeTracking >= 0.90f && enemy.Spec.MobilityEvasion >= 0.30f) score += 22f;
                if (unit.Spec.MeleeDisruptDuration > 0f && enemy.Spec.OptimalRange >= 25f) score += 26f;
                if (enemy.Spec.ArmorMitigation >= 0.35f && unit.Spec.MeleeArmorPen < 0.40f) score -= 24f; // Don't recklessly melee sieged Bastion!
                if (enemy.EnergyPercent < 50f) score += 14f;

                if (directive.IsInSynergyOverrideWindow && enemy.UnitId == directive.SynergyOverrideTargetUnitId)
                {
                    score += 36f;
                }
                if (teamCmd.Tempo == TempoLevel.FullPush) score += 16f;
                if (unit.Personality == PersonalityTag.Aggressive) score += 10f;
                if (unit.Personality == PersonalityTag.Cautious) score -= 12f;

                // Danger check: penalize diving into 3+ enemies alone
                int enemiesAroundTarget = CountEnemiesNearPoint(unit.Team, enemy.Position, allUnits, 11f);
                if (enemiesAroundTarget >= 3 && teamCmd.Tempo != TempoLevel.FullPush)
                {
                    score -= 28f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = enemy;
                }
            }

            return best;
        }

        private static UnitState SelectBestEnemyTarget(
            UnitState unit,
            EffectiveDirective directive,
            TeamCommandState teamCmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            out float bestScore,
            out bool triggeredAggressiveChase,
            DeterministicRng rng)
        {
            bestScore = -9999f;
            triggeredAggressiveChase = false;
            UnitState best = null;
            var stance = unit.GetActiveStanceSpec();

            for (int i = 0; i < allUnits.Count; i++)
            {
                var enemy = allUnits[i];
                if (!enemy.IsAlive || enemy.Team == unit.Team) continue;

                float dist = SimVec3.Distance(unit.Position, enemy.Position);
                if (dist > unit.Spec.MaxRange) continue;
                if (!graph.HasLineOfSight(unit.CurrentNodeId, enemy.CurrentNodeId)) continue;

                // Melee-preferring units score ranged poke slightly lower so CloseInForMelee wins naturally
                float score = unit.Spec.PrefersMeleeEngagement ? 44f : 56f;
                if (dist <= unit.Spec.OptimalRange) score += 12f;
                score += (100f - enemy.EnergyPercent) * 0.28f;

                if (unit.Spec.ArmorPenetration >= 0.6f && enemy.Spec.ArmorMitigation >= 0.3f) score += 20f;
                if (unit.Spec.TrackingAccuracy >= 0.8f && enemy.Spec.MobilityEvasion >= 0.3f) score += 16f;
                if (stance.FlankBacklineBias > 15f && enemy.Spec.ArmorMitigation < 0.12f) score += 18f;
                if (stance.ProtectAllyBias > 15f && enemy.Spec.MobilityEvasion >= 0.3f) score += 16f;
                if (enemy.ArmorBreakMarkTimer > 0f) score += 15f;

                if (directive.IsInSynergyOverrideWindow && enemy.UnitId == directive.SynergyOverrideTargetUnitId)
                {
                    score += 42f;
                }

                bool chase = false;
                if (unit.Personality == PersonalityTag.Aggressive && enemy.EnergyPercent < 30f && unit.EnergyPercent > 28f)
                {
                    score += 18f;
                    if (unit.IsBelowCaution && rng.NextFloat01() < 0.22f)
                    {
                        score += 22f;
                        chase = true;
                    }
                }
                else if (unit.Personality == PersonalityTag.Cautious && dist < 10f && unit.Spec.OptimalRange > 28f)
                {
                    score -= 18f;
                }

                score += stance.BurstAggressionBias * 0.4f;
                if (teamCmd.Tempo == TempoLevel.FullPush) score += 12f;
                if (teamCmd.Tempo == TempoLevel.ProbeRegroup) score -= 8f;

                if (score > bestScore)
                {
                    bestScore = score;
                    best = enemy;
                    triggeredAggressiveChase = chase;
                }
            }

            return best;
        }

        private static void ConsiderSkillCandidates(
            UnitState unit,
            EffectiveDirective directive,
            TeamCommandState teamCmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            float now,
            Action<UtilityDecision> consider,
            float retreatCoverBonus)
        {
            var stance = unit.GetActiveStanceSpec();

            for (int sIdx = 0; sIdx < unit.Spec.Skills.Length; sIdx++)
            {
                var skill = unit.Spec.Skills[sIdx];
                bool isLowCostCommanderSkill = skill.EnergyCost <= 7f;

                if (!directive.AllowHighCostSkills && !isLowCostCommanderSkill) continue;
                if (!unit.CanCastSkill(sIdx, skill.EnergyCost)) continue;

                float syncAdjust = -directive.SynergyHoldBurstPenalty;
                if (unit.Personality == PersonalityTag.Calm && teamCmd.Synergy == SynergyPolicy.SyncBurst)
                {
                    syncAdjust += directive.IsInSynergyOverrideWindow ? 26f : -12f;
                }
                if (directive.IsInSynergyOverrideWindow) syncAdjust += 24f;
                if (unit.OverdriveTimer > 0f) syncAdjust += 32f;

                switch (skill.Kind)
                {
                    case SkillKind.AssaultBurstDash:
                    {
                        var target = FindClosestVisibleEnemy(unit, graph, allUnits, skill.Range, preferHighEvasion: true);
                        if (target != null)
                        {
                            float score = 88f + stance.BurstAggressionBias + stance.MeleeBias * 0.4f + syncAdjust;
                            if (target.Spec.MobilityEvasion >= 0.3f) score += 20f;
                            if (target.EnergyPercent < 55f) score += 14f;
                            if (teamCmd.Tempo == TempoLevel.FullPush) score += 18f;
                            consider(new UtilityDecision
                            {
                                Kind = ActionKind.CastSkill,
                                SkillIndex = sIdx,
                                TargetUnitId = target.UnitId,
                                TargetNodeId = target.CurrentNodeId,
                                Score = score,
                                Label = skill.Name,
                                ReasonBubble = directive.IsInSynergyOverrideWindow ? "协同爆发突斩！" : "突进脉冲斩击！"
                            });
                        }
                        break;
                    }

                    case SkillKind.SkirmisherDisruptLeap:
                    {
                        var target = FindClosestVisibleEnemy(unit, graph, allUnits, skill.Range, preferLowArmor: true);
                        if (target != null)
                        {
                            float score = 86f + stance.FlankBacklineBias * 0.5f + stance.MeleeBias * 0.4f + syncAdjust;
                            if (target.Spec.OptimalRange >= 25f) score += 22f;
                            consider(new UtilityDecision
                            {
                                Kind = ActionKind.CastSkill,
                                SkillIndex = sIdx,
                                TargetUnitId = target.UnitId,
                                TargetNodeId = target.CurrentNodeId,
                                Score = score,
                                Label = skill.Name,
                                ReasonBubble = "跃迁贴脸干扰斩！"
                            });
                        }
                        break;
                    }

                    case SkillKind.BastionSiegeToggle:
                    {
                        var node = graph.GetNode(unit.CurrentNodeId);
                        bool goodPosition = node != null && (node.Type == NodeType.Choke || node.Type == NodeType.CaptureA || node.Type == NodeType.CaptureB);
                        var enemy = FindClosestVisibleEnemy(unit, graph, allUnits, skill.Range);
                        if (!unit.IsSieged && goodPosition && enemy != null && unit.EnergyPercent > 45f)
                        {
                            float score = 74f + stance.ChokeHoldBias * 0.6f + syncAdjust * 0.4f;
                            consider(new UtilityDecision
                            {
                                Kind = ActionKind.CastSkill,
                                SkillIndex = sIdx,
                                TargetUnitId = enemy.UnitId,
                                TargetNodeId = unit.CurrentNodeId,
                                Score = score,
                                Label = skill.Name,
                                ReasonBubble = "架设重火力封锁！"
                            });
                        }
                        break;
                    }

                    case SkillKind.SupportArmorPierceShot:
                    {
                        var target = FindClosestVisibleEnemy(unit, graph, allUnits, skill.Range, preferHighArmor: true);
                        if (target != null)
                        {
                            float score = 76f + syncAdjust;
                            if (target.Spec.ArmorMitigation >= 0.30f || target.IsSieged) score += 22f;
                            var curNode = graph.GetNode(unit.CurrentNodeId);
                            if (curNode != null && curNode.Type == NodeType.HighGround) score += 14f;
                            consider(new UtilityDecision
                            {
                                Kind = ActionKind.CastSkill,
                                SkillIndex = sIdx,
                                TargetUnitId = target.UnitId,
                                TargetNodeId = target.CurrentNodeId,
                                Score = score,
                                Label = skill.Name,
                                ReasonBubble = target.Spec.ArmorMitigation >= 0.30f ? "高台破甲标定！" : null
                            });
                        }
                        break;
                    }

                    case SkillKind.CommanderEnergyBarrier:
                    {
                        int activeOwned = CountActiveBarriersOwnedBy(unit.UnitId, graph);
                        if (activeOwned >= skill.MaxActiveDeployables) break;

                        var slot = PickBestBarrierSlot(unit, teamCmd, graph, allUnits, out string reason);
                        if (slot != null)
                        {
                            float score = 76f + stance.BarrierBias + retreatCoverBonus;
                            if (teamCmd.Synergy == SynergyPolicy.AmbushPocket) score += 18f;
                            if (teamCmd.Tempo == TempoLevel.EmergencyRetreat) score += 30f;
                            consider(new UtilityDecision
                            {
                                Kind = ActionKind.CastSkill,
                                SkillIndex = sIdx,
                                BarrierSlotId = slot.BarrierId,
                                TargetNodeId = unit.CurrentNodeId,
                                Score = score,
                                Label = skill.Name,
                                ReasonBubble = reason
                            });
                        }
                        break;
                    }

                    case SkillKind.CommanderTacticalPulse:
                    {
                        int alliesNearby = CountAlliesNear(unit, allUnits, skill.Radius);
                        if (alliesNearby >= 1)
                        {
                            float score = 70f + alliesNearby * 7f + stance.ProtectAllyBias * 0.5f;
                            if (teamCmd.Tempo == TempoLevel.FullPush || directive.IsInSynergyOverrideWindow) score += 24f;
                            consider(new UtilityDecision
                            {
                                Kind = ActionKind.CastSkill,
                                SkillIndex = sIdx,
                                TargetNodeId = unit.CurrentNodeId,
                                Score = score,
                                Label = skill.Name,
                                ReasonBubble = "释放战术增幅脉冲！"
                            });
                        }
                        break;
                    }
                }
            }
        }

        private static void ConsiderMovementCandidates(
            UnitState unit,
            EffectiveDirective directive,
            TeamCommandState teamCmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            UnitState visibleEnemy,
            Action<UtilityDecision> consider)
        {
            var stance = unit.GetActiveStanceSpec();
            int objectiveId = directive.PreferredObjectiveNodeId;

            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                var node = graph.Nodes[i];
                if (node.NodeId == unit.CurrentNodeId) continue;
                if (node.Type == NodeType.RepairStation) continue;

                if (!graph.TryGetNextStep(unit.CurrentNodeId, node.NodeId, unit.Spec.CanLeapHighGround, out _, out _, out float dist))
                    continue;

                float score = 26f - dist * 0.45f;

                // Danger awareness: avoid blindly walking into heavily outnumbered enemy nodes (D-004)
                int enemiesAtNode = CountUnitsAtNode(node.NodeId, unit.Team, isEnemy: true, allUnits);
                int alliesAtNode = CountUnitsAtNode(node.NodeId, unit.Team, isEnemy: false, allUnits);
                if (enemiesAtNode > alliesAtNode + 1 && teamCmd.Tempo != TempoLevel.FullPush)
                {
                    score -= (enemiesAtNode - alliesAtNode) * (unit.EnergyPercent < 65f ? 18f : 10f);
                }

                if (node.NodeId == objectiveId)
                {
                    score += directive.ForceCrossChokePush ? 56f : 34f;
                    if (directive.HoldOutsideChoke) score -= 36f;
                }

                if (directive.HoldOutsideChoke && node.Type == NodeType.Choke)
                {
                    bool alignsWithFocus = (objectiveId == GreyboxSector01MapFactory.NodeCaptureA && node.NodeId == GreyboxSector01MapFactory.NodeChokeA)
                        || (objectiveId == GreyboxSector01MapFactory.NodeCaptureB && node.NodeId == GreyboxSector01MapFactory.NodeChokeB)
                        || node.NodeId == GreyboxSector01MapFactory.NodeMidBuffer;
                    if (alignsWithFocus) score += 44f;
                }

                if (teamCmd.Synergy == SynergyPolicy.AmbushPocket && !directive.ForceCrossChokePush && !directive.IsOperatingIndependently)
                {
                    if (node.Type == NodeType.Choke || node.Type == NodeType.HighGround) score += 18f;
                    if (node.Type == NodeType.CaptureA || node.Type == NodeType.CaptureB) score -= 14f;
                }

                if (teamCmd.Synergy == SynergyPolicy.ProtectCore && teamCmd.CoreAnchorUnitId >= 0 && teamCmd.CoreAnchorUnitId != unit.UnitId && !directive.IsOperatingIndependently)
                {
                    var core = FindUnitById(allUnits, teamCmd.CoreAnchorUnitId);
                    if (core != null && core.IsAlive && node.NodeId == core.CurrentNodeId)
                    {
                        score += 26f;
                    }
                }

                if (node.Type == NodeType.HighGround && (stance.HighGroundBias > 0f || unit.Spec.OptimalRange >= 32f))
                {
                    score += 24f + stance.HighGroundBias * 0.8f;
                }
                if (node.Type == NodeType.Choke && stance.ChokeHoldBias > 0f)
                {
                    score += stance.ChokeHoldBias;
                }
                if (node.Type == NodeType.Flank && (stance.FlankBacklineBias > 0f || (unit.Spec.PrefersMeleeEngagement && enemiesAtNode == 0)))
                {
                    score += stance.FlankBacklineBias * 0.7f + 8f;
                }

                if (visibleEnemy == null && (node.NodeId == objectiveId || node.Type == NodeType.Choke))
                {
                    score += 24f;
                }

                consider(new UtilityDecision
                {
                    Kind = ActionKind.MoveToNode,
                    TargetNodeId = node.NodeId,
                    Score = score,
                    Label = $"转点→{node.Name}"
                });
            }
        }

        private static int PickSaferKiteNode(UnitState unit, UnitState threat, TacticalGraph graph, IReadOnlyList<UnitState> allUnits)
        {
            int bestNode = unit.CurrentNodeId;
            float bestScore = -9999f;
            var homeRepair = graph.FindNodeByType(NodeType.RepairStation, unit.Team);

            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var e = graph.Edges[i];
                if (e.NodeA != unit.CurrentNodeId && e.NodeB != unit.CurrentNodeId) continue;
                if (e.RequiresHighMobility && !unit.Spec.CanLeapHighGround) continue;
                if (graph.IsEdgeBlockedByBarrier(e)) continue;

                int candId = e.Other(unit.CurrentNodeId);
                var cand = graph.GetNode(candId);
                if (cand == null) continue;

                float distFromThreat = threat != null ? SimVec3.Distance(cand.Position, threat.Position) : 15f;
                int enemiesThere = CountUnitsAtNode(candId, unit.Team, isEnemy: true, allUnits);
                float score = distFromThreat - enemiesThere * 22f;
                if (cand.Type == NodeType.HighGround) score += 16f;
                if (homeRepair != null)
                {
                    score -= SimVec3.Distance(cand.Position, homeRepair.Position) * 0.15f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestNode = candId;
                }
            }
            return bestNode;
        }

        private static UnitState FindNearestAliveEnemy(UnitState unit, IReadOnlyList<UnitState> allUnits, out float minDist)
        {
            minDist = float.PositiveInfinity;
            UnitState best = null;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var e = allUnits[i];
                if (!e.IsAlive || e.Team == unit.Team) continue;
                float d = SimVec3.Distance(unit.Position, e.Position);
                if (d < minDist)
                {
                    minDist = d;
                    best = e;
                }
            }
            return best;
        }

        private static int CountEnemiesNearPoint(TeamSide myTeam, SimVec3 center, IReadOnlyList<UnitState> allUnits, float radius)
        {
            int c = 0;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (u.IsAlive && u.Team != myTeam && SimVec3.Distance(u.Position, center) <= radius) c++;
            }
            return c;
        }

        private static int CountUnitsAtNode(int nodeId, TeamSide myTeam, bool isEnemy, IReadOnlyList<UnitState> allUnits)
        {
            int c = 0;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (!u.IsAlive || u.CurrentNodeId != nodeId) continue;
                if (isEnemy ? u.Team != myTeam : u.Team == myTeam) c++;
            }
            return c;
        }

        private static UnitState FindClosestVisibleEnemy(
            UnitState unit,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            float maxRange,
            bool preferHighEvasion = false,
            bool preferLowArmor = false,
            bool preferHighArmor = false)
        {
            UnitState best = null;
            float bestPriority = float.NegativeInfinity;

            for (int i = 0; i < allUnits.Count; i++)
            {
                var e = allUnits[i];
                if (!e.IsAlive || e.Team == unit.Team) continue;
                float dist = SimVec3.Distance(unit.Position, e.Position);
                if (dist > maxRange) continue;
                if (!graph.HasLineOfSight(unit.CurrentNodeId, e.CurrentNodeId)) continue;

                float p = 50f - dist;
                if (preferHighEvasion) p += e.Spec.MobilityEvasion * 60f;
                if (preferLowArmor) p += (1f - e.Spec.ArmorMitigation) * 35f;
                if (preferHighArmor) p += (e.Spec.ArmorMitigation + (e.IsSieged ? 0.25f : 0f)) * 75f;
                if (p > bestPriority)
                {
                    bestPriority = p;
                    best = e;
                }
            }

            return best;
        }

        private static int CountActiveBarriersOwnedBy(int unitId, TacticalGraph graph)
        {
            int count = 0;
            for (int i = 0; i < graph.Barriers.Count; i++)
            {
                if (graph.Barriers[i].IsActive && graph.Barriers[i].OwnerUnitId == unitId) count++;
            }
            return count;
        }

        private static BarrierSlot PickBestBarrierSlot(
            UnitState unit,
            TeamCommandState teamCmd,
            TacticalGraph graph,
            IReadOnlyList<UnitState> allUnits,
            out string reason)
        {
            reason = "屏障封锁咽喉！";
            BarrierSlot best = null;
            float bestScore = 0f;

            bool anyLowAlly = false;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var a = allUnits[i];
                if (a.IsAlive && a.Team == unit.Team && a.EnergyPercent < 42f)
                {
                    anyLowAlly = true;
                    break;
                }
            }

            for (int i = 0; i < graph.Barriers.Count; i++)
            {
                var b = graph.Barriers[i];
                if (b.IsActive) continue;
                float dist = SimVec3.Distance(unit.Position, b.Center);
                if (dist > 38f) continue;

                int enemiesNear = 0;
                for (int u = 0; u < allUnits.Count; u++)
                {
                    var e = allUnits[u];
                    if (e.IsAlive && e.Team != unit.Team && (e.CurrentNodeId == b.NodeA || e.CurrentNodeId == b.NodeB))
                    {
                        enemiesNear++;
                    }
                }

                if (enemiesNear == 0 && !anyLowAlly && teamCmd.Tempo != TempoLevel.EmergencyRetreat) continue;

                float s = 20f + enemiesNear * 18f - dist * 0.3f;
                if (teamCmd.Tempo == TempoLevel.EmergencyRetreat || anyLowAlly)
                {
                    s += 24f;
                    reason = "放墙掩护残能撤退！";
                }
                else if (teamCmd.Synergy == SynergyPolicy.AmbushPocket)
                {
                    s += 16f;
                    reason = "屏障关门切割阵型！";
                }

                if (s > bestScore)
                {
                    bestScore = s;
                    best = b;
                }
            }

            return best;
        }

        private static BarrierSlot FindRelevantEnemyBarrier(UnitState unit, int objectiveNodeId, TacticalGraph graph)
        {
            BarrierSlot closest = null;
            float minDist = float.PositiveInfinity;
            for (int i = 0; i < graph.Barriers.Count; i++)
            {
                var b = graph.Barriers[i];
                if (!b.IsActive || b.OwnerTeam == unit.Team) continue;
                if (b.NodeA == unit.CurrentNodeId || b.NodeB == unit.CurrentNodeId || b.NodeA == objectiveNodeId || b.NodeB == objectiveNodeId)
                {
                    float d = SimVec3.Distance(unit.Position, b.Center);
                    if (d < minDist)
                    {
                        minDist = d;
                        closest = b;
                    }
                }
            }
            return closest;
        }

        private static int CountAlliesNear(UnitState unit, IReadOnlyList<UnitState> allUnits, float radius)
        {
            int c = 0;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var a = allUnits[i];
                if (a.IsAlive && a.Team == unit.Team && a.UnitId != unit.UnitId && SimVec3.Distance(a.Position, unit.Position) <= radius)
                {
                    c++;
                }
            }
            return c;
        }

        private static UnitState FindUnitById(IReadOnlyList<UnitState> allUnits, int id)
        {
            for (int i = 0; i < allUnits.Count; i++)
            {
                if (allUnits[i].UnitId == id) return allUnits[i];
            }
            return null;
        }
    }

    /// <summary>
    /// Autonomous AI Coach controlling the opponent team through the exact same TeamCommandState API as the player.
    /// </summary>
    public sealed class OpponentCoachAI
    {
        private float _thinkTimer;

        public void Tick(
            float dt,
            TeamCommandState cmd,
            IReadOnlyList<UnitState> allUnits,
            AirdropState airdrop,
            float pointAProgress,
            float pointBProgress,
            SimBalanceConfig config)
        {
            _thinkTimer -= dt;
            if (_thinkTimer > 0f) return;
            _thinkTimer = 3.5f;

            int aliveAllies = 0;
            float avgEnergy = 0f;
            int enemiesAtA = 0;
            int enemiesAtB = 0;

            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (!u.IsAlive) continue;
                if (u.Team == cmd.Team)
                {
                    aliveAllies++;
                    avgEnergy += u.EnergyPercent;
                }
                else
                {
                    if (u.CurrentNodeId == GreyboxSector01MapFactory.NodeCaptureA || u.CurrentNodeId == GreyboxSector01MapFactory.NodeChokeA) enemiesAtA++;
                    if (u.CurrentNodeId == GreyboxSector01MapFactory.NodeCaptureB || u.CurrentNodeId == GreyboxSector01MapFactory.NodeChokeB) enemiesAtB++;
                }
            }

            if (aliveAllies > 0) avgEnergy /= aliveAllies;

            if (airdrop.IsWarningOrAvailable && aliveAllies >= 3 && avgEnergy > 50f)
            {
                cmd.TrySetAirdropPriority(true, true);
            }
            else if (enemiesAtA > enemiesAtB || pointAProgress > pointBProgress + 20f)
            {
                cmd.TrySetFocus(StrategicFocus.FocusA);
            }
            else if (enemiesAtB > enemiesAtA || pointBProgress > pointAProgress + 20f)
            {
                cmd.TrySetFocus(StrategicFocus.FocusB);
            }
            else
            {
                cmd.TrySetFocus(StrategicFocus.SplitPush);
            }

            if (aliveAllies <= 2 && avgEnergy < 45f && cmd.DeploymentSlots >= 1f)
            {
                cmd.TrySetTempo(TempoLevel.EmergencyRetreat, config, allUnits);
            }
            else if (aliveAllies == 4 && avgEnergy > 76f && cmd.DeploymentSlots >= 2f)
            {
                cmd.TrySetSynergy(SynergyPolicy.SyncBurst, config);
                cmd.TrySetTempo(TempoLevel.FullPush, config, allUnits);
            }
            else if (avgEnergy < 52f)
            {
                cmd.TrySetTempo(TempoLevel.ProbeRegroup, config, allUnits);
            }
            else if (cmd.Tempo == TempoLevel.ProbeRegroup && avgEnergy > 70f)
            {
                cmd.TrySetTempo(TempoLevel.NormalSkirmish, config, allUnits);
            }
        }
    }
}
