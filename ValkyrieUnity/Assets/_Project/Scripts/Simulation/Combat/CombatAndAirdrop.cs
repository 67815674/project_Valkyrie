using System;
using System.Collections.Generic;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Units;

namespace Valkyrie.Simulation.Combat
{
    /// <summary>
    /// Implements GDD §6.2 spatial damage formula + D-004 melee & active jet-dodge evasion rules:
    /// EffectiveDamage = BasePower × RangeFalloff × TerrainMod × MobilityEvasionMod × ArmorPenMod
    /// </summary>
    public static class CombatResolver
    {
        public struct DamageBreakdown
        {
            public float BasePower;
            public float RangeFalloff;
            public float TerrainMod;
            public float MobilityEvasionMod;
            public float ArmorPenMod;
            public float FinalDamage;
        }

        public static DamageBreakdown ComputeDamage(
            UnitState attacker,
            UnitState target,
            float basePower,
            TacticalGraph graph,
            SimBalanceConfig config,
            float extraArmorPen = 0f,
            float extraTracking = 0f,
            bool isMelee = false,
            bool isMovingFirePenalty = false,
            bool hasProtectCoreAura = false,
            bool isAttackerOverloaded = false,
            bool isAmbushExposed = false)
        {
            float dist = SimVec3.Distance(attacker.Position, target.Position);

            // 1. Range falloff (melee has no range falloff)
            float rangeFalloff = 1.0f;
            if (!isMelee && dist > attacker.Spec.OptimalRange)
            {
                float span = Math.Max(1f, attacker.Spec.MaxRange - attacker.Spec.OptimalRange);
                float over = SimMath.Clamp01((dist - attacker.Spec.OptimalRange) / span);
                rangeFalloff = SimMath.Lerp(1.0f, 0.52f, over);
            }

            // 2. Terrain modifier (High ground + Cover Slot + Rear flank; melee bypasses low cover)
            float terrainMod = 1.0f;
            float elevDelta = attacker.Position.Y - target.Position.Y;
            if (!isMelee)
            {
                if (elevDelta >= 2.0f) terrainMod *= config.HighGroundDamageBonus;
                else if (elevDelta <= -2.0f) terrainMod *= config.LowToHighDamagePenalty;
            }

            var slot = target.AssignedSlotId >= 0 ? graph.GetSlot(target.AssignedSlotId) : null;
            SimVec3 dirTargetToAttacker = (attacker.Position - target.Position).FlatNormalized;
            bool isRearFlank = SimVec3.Dot(target.Forward.FlatNormalized, dirTargetToAttacker) < -0.35f;

            int crossfireCount = target.IncomingAttackersCount;
            bool coverBrokenByCrossfire = crossfireCount >= 3;

            if (!isMelee && !coverBrokenByCrossfire && slot != null && !target.IsMoving)
            {
                float coverAlign = SimVec3.Dot(slot.CoverFacing, dirTargetToAttacker);
                if (coverAlign > 0.2f && elevDelta < 2.5f)
                {
                    terrainMod *= (1f - slot.CoverReduction);
                }
            }

            if (target.FormationRow == FormationRow.Front && !isRearFlank)
            {
                terrainMod *= 0.94f;
            }

            if (target.DroneBuffTimer > 0f)
            {
                terrainMod *= 0.85f;
            }

            if (hasProtectCoreAura)
            {
                terrainMod *= config.ProtectCoreMitigationScale;
            }

            if (isRearFlank)
            {
                terrainMod *= config.RearFlankDamageBonus;
            }

            // 3. Mobility evasion + Active Jet-Dodge + Disengage retreat evasion (D-004)
            float baseTracking = isMelee ? attacker.Spec.MeleeTracking : attacker.Spec.TrackingAccuracy;
            if (!isMelee && attacker.FormationRow == FormationRow.Back)
            {
                baseTracking += 0.06f;
            }
            float tracking = SimMath.Clamp01(baseTracking + extraTracking);
            if (!isMelee && attacker.DisruptedAimTimer > 0f)
            {
                tracking *= 0.42f;
            }

            float targetEvasion = target.IsSieged ? 0f : target.Spec.MobilityEvasion;
            if (target.IsMoving) targetEvasion = Math.Min(0.58f, targetEvasion + 0.10f);
            if (target.IsRetreating) targetEvasion = Math.Min(0.75f, targetEvasion + config.RetreatEvasionBonus);
            if (target.IsDodging)
            {
                // Active thruster sidestep dodges most incoming ranged shots; melee sweeps still catch part of it
                float dodgeGain = isMelee ? config.JetDodgeEvasionBonus * 0.35f : config.JetDodgeEvasionBonus;
                targetEvasion = Math.Min(0.85f, targetEvasion + dodgeGain);
            }

            if (crossfireCount >= 3)
            {
                targetEvasion *= config.Crossfire3EvasionScale;
            }
            else if (crossfireCount == 2)
            {
                targetEvasion *= config.Crossfire2EvasionScale;
            }

            float effectiveEvasion = targetEvasion * (1f - tracking * (isMelee ? 0.90f : 0.78f));
            float mobilityMod = SimMath.Clamp(1f - effectiveEvasion, 0.22f, 1.05f);

            // 4. Armor mitigation vs Armor Penetration
            float armor = target.Spec.ArmorMitigation;
            if (target.IsSieged && !isRearFlank)
            {
                armor = Math.Min(0.62f, armor + 0.18f);
            }
            if (target.ArmorBreakMarkTimer > 0f)
            {
                armor *= 0.45f;
            }
            float basePen = isMelee ? attacker.Spec.MeleeArmorPen : attacker.Spec.ArmorPenetration;
            float pen = SimMath.Clamp01(basePen + extraArmorPen);
            float effectiveArmor = armor * (1f - pen);
            float armorPenMod = SimMath.Clamp(1f - effectiveArmor, 0.32f, 1.0f);

            // Channel & buff multipliers
            float channelScale = isMelee ? config.MeleeDamageScale : config.RangedDamageScale;
            float buffMult = config.GlobalDamageScale * channelScale;
            if (!isMelee && attacker.IsSieged) buffMult *= 1.28f;
            if (isMovingFirePenalty) buffMult *= config.MovingFirePenaltyForHeavy;
            if (attacker.TacticalPulseBuffTimer > 0f) buffMult *= 1.16f;
            if (!isMelee && attacker.DisruptedAimTimer > 0f) buffMult *= 0.72f;
            if (target.ArmorBreakMarkTimer > 0f) buffMult *= 1.12f;
            if (attacker.InspiredTimer > 0f) buffMult *= config.InspireDamageMultiplier;
            if (isAttackerOverloaded) buffMult *= config.TeamOverloadDamageMultiplier;
            if (isAmbushExposed || target.AmbushExposedTimer > 0f) buffMult *= config.AmbushExposedDamageMultiplier;
            if (crossfireCount >= 3) buffMult *= config.Crossfire3DamageMultiplier;
            else if (crossfireCount == 2) buffMult *= config.Crossfire2DamageMultiplier;

            float finalDmg = basePower * rangeFalloff * terrainMod * mobilityMod * armorPenMod * buffMult;
            return new DamageBreakdown
            {
                BasePower = basePower,
                RangeFalloff = rangeFalloff,
                TerrainMod = terrainMod,
                MobilityEvasionMod = mobilityMod,
                ArmorPenMod = armorPenMod,
                FinalDamage = Math.Max(0.8f, finalDmg)
            };
        }

        public static bool ApplyEnergyDamage(
            UnitState attacker,
            UnitState target,
            float damage,
            float now,
            SimEventBus events,
            out bool ejected)
        {
            ejected = false;
            if (!target.IsAlive) return false;

            float prevEnergyPct = target.EnergyPercent;
            float incoming = Math.Max(0f, damage);
            float shieldAbsorbed = 0f;
            if (target.Shield > 0f && incoming > 0f)
            {
                shieldAbsorbed = Math.Min(target.Shield, incoming);
                target.Shield -= shieldAbsorbed;
                incoming -= shieldAbsorbed;
                if (target.Shield <= 0.01f)
                {
                    target.Shield = 0f;
                    target.ShieldTimer = 0f;
                }
            }

            float applied = Math.Min(target.Energy, incoming);
            target.Energy -= applied;
            target.LastDamagedTime = now;
            target.LastCombatActivityTime = now;
            if (attacker != null)
            {
                attacker.LastCombatActivityTime = now;
            }
            target.RecentDamageTaken += applied + shieldAbsorbed * 0.35f;
            if (attacker != null && attacker.UnitId >= 1 && attacker.UnitId <= 64)
            {
                target.RecentAttackerMask |= 1UL << (attacker.UnitId - 1);
                target.IncomingAttackersCount = SimMath.PopCount(target.RecentAttackerMask);
            }
            else if (attacker != null)
            {
                target.IncomingAttackersCount++;
            }

            // Immediate reactive AI interrupt if dropping below caution or taking sudden burst (D-004)
            if ((prevEnergyPct >= target.EffectiveCautionThreshold && target.EnergyPercent < target.EffectiveCautionThreshold)
                || target.RecentDamageTaken >= 14f
                || target.IncomingAttackersCount >= 2)
            {
                target.NeedImmediateRethink = true;
            }

            if (attacker != null)
            {
                attacker.Stats.EffectiveDamageDealt += applied + shieldAbsorbed;
            }

            if (target.Energy <= 0.01f)
            {
                target.Energy = 0f;
                target.Shield = 0f;
                target.ShieldTimer = 0f;
                target.Emotion = 0f;
                target.EmotionReadyNotified = false;
                target.InspiredTimer = 0f;
                target.AmbushExposedTimer = 0f;
                target.IsAlive = false;
                target.IsMoving = false;
                target.IsClosingForMelee = false;
                target.IsRetreating = false;
                target.IsSieged = false;
                target.CarriedAirdrop = AirdropItemType.None;
                target.Stats.TimesEjected++;
                if (attacker != null)
                {
                    attacker.Stats.EjectionsCaused++;
                }
                ejected = true;
            }

            return true;
        }
    }

    public enum AirdropPhase
    {
        Inactive = 0,
        Warning = 1,
        Available = 2,
        Carried = 3
    }

    public sealed class AirdropState
    {
        public AirdropPhase Phase = AirdropPhase.Inactive;
        public AirdropItemType ItemType = AirdropItemType.None;
        public bool IsBuffDrop;
        public TacticalCardType PendingCardType = TacticalCardType.None;
        public TeamBuffType PendingBuffType = TeamBuffType.None;
        public int NodeId = GreyboxSector01MapFactory.NodeAirdropCenter;
        public float CountdownTimer;
        public int CarrierUnitId = -1;
        public float NextScheduleTime;

        public bool IsWarningOrAvailable => Phase == AirdropPhase.Warning || Phase == AirdropPhase.Available;

        public string GetRewardDisplayName()
        {
            if (IsBuffDrop && PendingBuffType != TeamBuffType.None)
            {
                return $"增幅:{TacticalCardCatalog.GetBuffName(PendingBuffType)}";
            }
            if (PendingCardType != TacticalCardType.None)
            {
                return $"卡牌:{TacticalCardCatalog.GetCardName(PendingCardType)}";
            }
            return GetItemDisplayName(ItemType);
        }

        public static string GetItemDisplayName(AirdropItemType item)
        {
            switch (item)
            {
                case AirdropItemType.EnergyBattery: return "高纯度能源电池";
                case AirdropItemType.OverdriveCore: return "过载核心";
                case AirdropItemType.EmpGrenade: return "EMP 干扰雷";
                case AirdropItemType.TacticalDrone: return "便携战术无人机";
                default: return "无";
            }
        }
    }

    public sealed class AirdropSystem
    {
        public readonly AirdropState State = new AirdropState();

        public AirdropSystem(SimBalanceConfig config)
        {
            State.NextScheduleTime = config.FirstAirdropTime;
        }

        public void Tick(
            float dt,
            float now,
            TacticalGraph graph,
            IReadOnlyList<UnitState> units,
            SimBalanceConfig config,
            DeterministicRng rng,
            SimEventBus events,
            Action onAirdropResolvedOrExpired,
            bool useCardAndBuffDrops = false)
        {
            switch (State.Phase)
            {
                case AirdropPhase.Inactive:
                    if (now >= State.NextScheduleTime)
                    {
                        State.Phase = AirdropPhase.Warning;
                        State.NodeId = useCardAndBuffDrops
                            ? PickRandomDropNode(rng)
                            : GreyboxSector01MapFactory.NodeAirdropCenter;
                        State.ItemType = (AirdropItemType)rng.NextInt(1, 5);
                        if (useCardAndBuffDrops)
                        {
                            State.IsBuffDrop = rng.NextFloat01() >= config.AirdropCardChance;
                            State.PendingCardType = State.IsBuffDrop ? TacticalCardType.None : TacticalCardCatalog.RollRandomCard(rng);
                            State.PendingBuffType = State.IsBuffDrop ? TacticalCardCatalog.RollRandomBuff(rng) : TeamBuffType.None;
                        }
                        else
                        {
                            State.IsBuffDrop = false;
                            State.PendingCardType = TacticalCardType.None;
                            State.PendingBuffType = TeamBuffType.None;
                        }
                        State.CountdownTimer = config.AirdropWarningDuration;
                        var node = graph.GetNode(State.NodeId);
                        string nodeName = node != null ? node.Name : "空投区";
                        events.Emit(new SimEvent
                        {
                            Timestamp = now,
                            Type = SimEventType.AirdropWarned,
                            NodeOrSlotId = State.NodeId,
                            ToPos = node != null ? node.Position : SimVec3.Zero,
                            Value = State.CountdownTimer,
                            Message = $"空投预警[{nodeName}]：{State.GetRewardDisplayName()} ({State.CountdownTimer:F0}s)"
                        });
                    }
                    break;

                case AirdropPhase.Warning:
                    State.CountdownTimer -= dt;
                    if (State.CountdownTimer <= 0f)
                    {
                        State.Phase = AirdropPhase.Available;
                        State.CountdownTimer = config.AirdropExpireDuration;
                        var node = graph.GetNode(State.NodeId);
                        string nodeName = node != null ? node.Name : "空投区";
                        events.Emit(new SimEvent
                        {
                            Timestamp = now,
                            Type = SimEventType.AirdropSpawned,
                            NodeOrSlotId = State.NodeId,
                            ToPos = node != null ? node.Position : SimVec3.Zero,
                            Message = $"空投落地[{nodeName}]：{State.GetRewardDisplayName()}"
                        });
                    }
                    break;

                case AirdropPhase.Available:
                    State.CountdownTimer -= dt;
                    if (State.CountdownTimer <= 0f)
                    {
                        ResetToInactive(now, config);
                        onAirdropResolvedOrExpired?.Invoke();
                    }
                    break;

                case AirdropPhase.Carried:
                    UnitState carrier = FindUnit(units, State.CarrierUnitId);
                    if (carrier == null || !carrier.IsAlive || carrier.CarriedAirdrop == AirdropItemType.None)
                    {
                        ResetToInactive(now, config);
                    }
                    break;
            }
        }

        public bool TryPickup(
            UnitState unit,
            float now,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            SimEventBus events,
            Action onAirdropPicked,
            Action<UnitState, AirdropState> customRewardHandler = null)
        {
            if (State.Phase != AirdropPhase.Available) return false;
            if (!unit.IsAlive || unit.CurrentNodeId != State.NodeId || unit.IsMoving) return false;

            var item = State.ItemType;
            string rewardLabel = customRewardHandler != null ? State.GetRewardDisplayName() : AirdropState.GetItemDisplayName(item);
            unit.Stats.AirdropsSecured++;

            events.Emit(new SimEvent
            {
                Timestamp = now,
                Type = SimEventType.AirdropPicked,
                Team = unit.Team,
                SourceUnitId = unit.UnitId,
                NodeOrSlotId = State.NodeId,
                ToPos = unit.Position,
                Message = $"{unit.Spec.DisplayName} 抢下 {rewardLabel}"
            });

            if (customRewardHandler != null)
            {
                customRewardHandler(unit, State);
                ResetToInactive(now, config);
                onAirdropPicked?.Invoke();
                return true;
            }

            bool shouldCarry = unit.Spec.CanCarryAirdrop
                && (item == AirdropItemType.EnergyBattery || item == AirdropItemType.OverdriveCore)
                && FindNeedyAllyForDelivery(unit, allUnits) != null;

            if (shouldCarry)
            {
                State.Phase = AirdropPhase.Carried;
                State.CarrierUnitId = unit.UnitId;
                unit.CarriedAirdrop = item;
                events.Emit(new SimEvent
                {
                    Timestamp = now,
                    Type = SimEventType.ReasonBubble,
                    Team = unit.Team,
                    SourceUnitId = unit.UnitId,
                    ToPos = unit.Position,
                    Message = "高速运送空投回援！"
                });
            }
            else
            {
                ApplyItemEffect(unit, unit, item, now, allUnits, config, events);
                ResetToInactive(now, config);
            }

            onAirdropPicked?.Invoke();
            return true;
        }

        public bool TryDeliverCarriedItem(
            UnitState carrier,
            float now,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            SimEventBus events)
        {
            if (State.Phase != AirdropPhase.Carried || State.CarrierUnitId != carrier.UnitId) return false;
            if (!carrier.IsAlive || carrier.CarriedAirdrop == AirdropItemType.None) return false;

            UnitState recipient = FindNeedyAllyForDelivery(carrier, allUnits) ?? carrier;
            if (recipient != carrier && SimVec3.Distance(carrier.Position, recipient.Position) > 10f && carrier.CurrentNodeId != recipient.CurrentNodeId)
            {
                return false;
            }

            var item = carrier.CarriedAirdrop;
            carrier.CarriedAirdrop = AirdropItemType.None;
            ApplyItemEffect(carrier, recipient, item, now, allUnits, config, events);
            ResetToInactive(now, config);
            return true;
        }

        public static UnitState FindNeedyAllyForDelivery(UnitState carrier, IReadOnlyList<UnitState> allUnits)
        {
            UnitState best = null;
            float lowestEnergy = 78f;
            for (int i = 0; i < allUnits.Count; i++)
            {
                var u = allUnits[i];
                if (!u.IsAlive || u.Team != carrier.Team || u.UnitId == carrier.UnitId) continue;
                if (u.EnergyPercent < lowestEnergy)
                {
                    lowestEnergy = u.EnergyPercent;
                    best = u;
                }
            }
            return best;
        }

        private void ApplyItemEffect(
            UnitState source,
            UnitState recipient,
            AirdropItemType item,
            float now,
            IReadOnlyList<UnitState> allUnits,
            SimBalanceConfig config,
            SimEventBus events)
        {
            switch (item)
            {
                case AirdropItemType.EnergyBattery:
                    for (int i = 0; i < allUnits.Count; i++)
                    {
                        var ally = allUnits[i];
                        if (!ally.IsAlive || ally.Team != source.Team) continue;
                        if (ally.UnitId == recipient.UnitId || SimVec3.Distance(ally.Position, recipient.Position) <= 14f)
                        {
                            float restore = ally.UnitId == recipient.UnitId ? config.AirdropBatteryEnergyRestore : config.AirdropBatteryEnergyRestore * 0.55f;
                            ally.Energy = SimMath.Clamp(ally.Energy + restore, 0f, ally.MaxEnergy);
                        }
                    }
                    break;

                case AirdropItemType.OverdriveCore:
                    recipient.OverdriveTimer = Math.Max(recipient.OverdriveTimer, config.AirdropOverdriveDuration);
                    break;

                case AirdropItemType.EmpGrenade:
                    for (int i = 0; i < allUnits.Count; i++)
                    {
                        var enemy = allUnits[i];
                        if (!enemy.IsAlive || enemy.Team == source.Team) continue;
                        if (SimVec3.Distance(enemy.Position, source.Position) <= 28f)
                        {
                            enemy.Energy = Math.Max(4f, enemy.Energy - config.AirdropEmpEnergyDrain);
                            enemy.EmpSilencedTimer = Math.Max(enemy.EmpSilencedTimer, config.AirdropEmpSilenceDuration);
                        }
                    }
                    break;

                case AirdropItemType.TacticalDrone:
                    for (int i = 0; i < allUnits.Count; i++)
                    {
                        var ally = allUnits[i];
                        if (!ally.IsAlive || ally.Team != source.Team) continue;
                        ally.DroneBuffTimer = Math.Max(ally.DroneBuffTimer, config.AirdropDroneDuration);
                    }
                    break;
            }

            events.Emit(new SimEvent
            {
                Timestamp = now,
                Type = SimEventType.AirdropDelivered,
                Team = source.Team,
                SourceUnitId = source.UnitId,
                TargetUnitId = recipient.UnitId,
                ToPos = recipient.Position,
                Message = $"{AirdropState.GetItemDisplayName(item)} 生效 → {recipient.Spec.DisplayName}"
            });
        }

        private static int PickRandomDropNode(DeterministicRng rng)
        {
            float roll = rng.NextFloat01();
            if (roll < 0.60f) return GreyboxSector01MapFactory.NodeAirdropCenter;
            if (roll < 0.76f) return GreyboxSector01MapFactory.NodeFlankWest;
            if (roll < 0.92f) return GreyboxSector01MapFactory.NodeFlankEast;
            return GreyboxSector01MapFactory.NodeMidBuffer;
        }

        private void ResetToInactive(float now, SimBalanceConfig config)
        {
            State.Phase = AirdropPhase.Inactive;
            State.ItemType = AirdropItemType.None;
            State.IsBuffDrop = false;
            State.PendingCardType = TacticalCardType.None;
            State.PendingBuffType = TeamBuffType.None;
            State.CarrierUnitId = -1;
            State.CountdownTimer = 0f;
            State.NextScheduleTime = now + config.AirdropInterval;
        }

        private static UnitState FindUnit(IReadOnlyList<UnitState> units, int id)
        {
            for (int i = 0; i < units.Count; i++)
            {
                if (units[i].UnitId == id) return units[i];
            }
            return null;
        }
    }
}
