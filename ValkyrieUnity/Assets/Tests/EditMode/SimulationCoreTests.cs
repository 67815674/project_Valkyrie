using System.Collections.Generic;
using NUnit.Framework;
using Valkyrie.Simulation.AI;
using Valkyrie.Simulation.Combat;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Match;
using Valkyrie.Simulation.Units;

namespace Valkyrie.Tests.EditMode
{
    public sealed class SimulationCoreTests
    {
        [Test]
        public void CombatFormula_MechanicCountersWorkOrganically()
        {
            var graph = GreyboxSector01MapFactory.Create();
            var cfg = new SimBalanceConfig();

            var assault = MakeUnit(1, TeamSide.Attacker, PrototypeRosterFactory.CreateAssault(), new SimVec3(0f, 0f, 0f));
            var skirmisher = MakeUnit(2, TeamSide.Defender, PrototypeRosterFactory.CreateSkirmisher(), new SimVec3(0f, 0f, 12f));
            var bastion = MakeUnit(3, TeamSide.Defender, PrototypeRosterFactory.CreateBastion(), new SimVec3(0f, 0f, 12f));
            var support = MakeUnit(4, TeamSide.Attacker, PrototypeRosterFactory.CreateSupport(), new SimVec3(0f, 4f, -8f));

            // 1. Assault high tracking deals much higher effective ratio vs evasive Skirmisher than low-tracking Bastion
            var assaultVsSkirm = CombatResolver.ComputeDamage(assault, skirmisher, 20f, graph, cfg);
            var supportVsSkirm = CombatResolver.ComputeDamage(support, skirmisher, 20f, graph, cfg);
            Assert.Greater(assaultVsSkirm.MobilityEvasionMod, supportVsSkirm.MobilityEvasionMod,
                "High tracking (Assault) should counter Skirmisher evasion better than low tracking.");

            // 2. Support high ArmorPenetration melts Bastion armor far more effectively than Assault
            bastion.IsSieged = true;
            bastion.Forward = new SimVec3(0f, 0f, -1f); // Facing attackers
            var supportVsBastion = CombatResolver.ComputeDamage(support, bastion, 20f, graph, cfg);
            var assaultVsBastion = CombatResolver.ComputeDamage(assault, bastion, 20f, graph, cfg);
            Assert.Greater(supportVsBastion.ArmorPenMod, assaultVsBastion.ArmorPenMod + 0.25f,
                "Support armor penetration should pierce sieged Bastion armor.");
            Assert.Greater(supportVsBastion.TerrainMod, 1.1f,
                "Support on High Ground (+4m) should receive elevation damage bonus.");

            // 3. Rear flank bypasses Bastion frontal siege mitigation & gains flank bonus
            var rearFlanker = MakeUnit(5, TeamSide.Attacker, PrototypeRosterFactory.CreateSkirmisher(), new SimVec3(0f, 0f, 22f));
            var rearShot = CombatResolver.ComputeDamage(rearFlanker, bastion, 20f, graph, cfg);
            Assert.Greater(rearShot.TerrainMod, 1.2f, "Attacking from behind should grant rear flank bonus.");
        }

        [Test]
        public void SingleEnergyBar_ZeroEnergyEjectsAndDeductsAttackerTicket()
        {
            var world = new SimWorld(seed: 101);
            world.EnableDefenderCoachAI = false;
            int startTickets = world.AttackerTickets;

            var attacker = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var defender = FindUnit(world, TeamSide.Defender, DesignDirection.Bastion);
            Assert.IsNotNull(attacker);
            Assert.IsNotNull(defender);

            // Place defender in LOS of attacker and bring attacker energy low
            attacker.Energy = 2f;
            attacker.IsMoving = false;
            attacker.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            attacker.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeCaptureA).Position;
            defender.IsMoving = false;
            defender.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            defender.Position = attacker.Position + new SimVec3(2f, 0f, 2f);
            defender.CurrentTargetUnitId = attacker.UnitId;
            defender.AttackCooldown = 0f;
            defender.MeleeCooldown = 0f;

            for (int i = 0; i < 10 && attacker.IsAlive; i++)
            {
                world.Tick(0.05f);
            }

            Assert.IsFalse(attacker.IsAlive, "Attacker should eject when energy hits 0.");
            Assert.AreEqual(startTickets - 1, world.AttackerTickets, "Attacker ejection must deduct 1 ticket.");
            Assert.Greater(attacker.RespawnTimer, 0f, "Ejected unit should enter respawn countdown.");
        }

        [Test]
        public void CommandPriority_ThreeLayerConflictResolution()
        {
            var world = new SimWorld(seed: 202);
            var cmd = world.AttackerCommands;
            var skirmisher = FindUnit(world, TeamSide.Attacker, DesignDirection.Skirmisher);
            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var enemyTarget = FindUnit(world, TeamSide.Defender, DesignDirection.Bastion);

            // Switch Skirmisher to SpecialA (Airdrop Hunter - detached)
            Assert.IsTrue(cmd.TrySetUnitStance(skirmisher, StanceSlot.SpecialA, world.Config));
            // Switch team to ProbeRegroup (gentle tempo)
            Assert.IsTrue(cmd.TrySetTempo(TempoLevel.ProbeRegroup, world.Config, world.Units));

            // Layer 2: Detached Skirmisher ignores ProbeRegroup choke lock while Assault obeys
            var skirmDir = CommandPriorityResolver.Resolve(skirmisher, cmd, world.Graph, world.Config, airdropActive: true);
            var assaultDir = CommandPriorityResolver.Resolve(assault, cmd, world.Graph, world.Config, airdropActive: true);
            Assert.IsTrue(skirmDir.IsOperatingIndependently);
            Assert.IsFalse(skirmDir.HoldOutsideChoke);
            Assert.AreEqual(GreyboxSector01MapFactory.NodeAirdropCenter, skirmDir.PreferredObjectiveNodeId);
            Assert.IsTrue(assaultDir.HoldOutsideChoke);

            // Layer 3: Synergy window overrides non-detached Assault, but NOT detached Skirmisher
            cmd.TriggerSynergyWindow(targetUnitId: enemyTarget.UnitId, world.Config);
            skirmDir = CommandPriorityResolver.Resolve(skirmisher, cmd, world.Graph, world.Config, airdropActive: true);
            assaultDir = CommandPriorityResolver.Resolve(assault, cmd, world.Graph, world.Config, airdropActive: true);
            Assert.IsTrue(assaultDir.IsInSynergyOverrideWindow);
            Assert.IsFalse(skirmDir.IsInSynergyOverrideWindow);

            // Layer 1: Emergency Retreat overrides even detached Skirmisher unless manual Rearguard override is toggled
            Assert.IsTrue(cmd.TrySetTempo(TempoLevel.EmergencyRetreat, world.Config, world.Units));
            skirmDir = CommandPriorityResolver.Resolve(skirmisher, cmd, world.Graph, world.Config, airdropActive: true);
            Assert.IsTrue(skirmDir.ForceRetreatToRepair);

            Assert.IsTrue(cmd.ToggleRearguardDuringRetreat(skirmisher));
            skirmDir = CommandPriorityResolver.Resolve(skirmisher, cmd, world.Graph, world.Config, airdropActive: true);
            Assert.IsFalse(skirmDir.ForceRetreatToRepair, "Manual rearguard click should release unit from retreat.");
        }

        [Test]
        public void TempoAutoFallback_FullPushAndEmergencyRetreatRevertAutomatically()
        {
            var world = new SimWorld(seed: 303);
            world.EnableDefenderCoachAI = false;
            var cmd = world.AttackerCommands;

            float slotsBefore = cmd.DeploymentSlots;
            Assert.IsTrue(cmd.TrySetTempo(TempoLevel.FullPush, world.Config, world.Units));
            Assert.AreEqual(slotsBefore - world.Config.ExtremeTempoSlotCost, cmd.DeploymentSlots, 0.01f);

            // Advance past FullPush duration -> must auto-revert to NormalSkirmish
            int steps = (int)((world.Config.FullPushDurationSeconds + 1.5f) / 0.05f);
            for (int i = 0; i < steps && !world.IsMatchOver; i++)
            {
                world.Tick(0.05f);
            }
            Assert.AreEqual(TempoLevel.NormalSkirmish, cmd.Tempo, "FullPush must auto-revert to NormalSkirmish.");

            // Trigger Emergency Retreat while squad is safely out of combat & high energy -> must auto-transition to ProbeRegroup
            Assert.IsTrue(cmd.TrySetTempo(TempoLevel.EmergencyRetreat, world.Config, world.Units));
            var repairPos = world.Graph.GetNode(GreyboxSector01MapFactory.NodeAttackerRepair).Position;
            for (int i = 0; i < world.Units.Count; i++)
            {
                if (world.Units[i].Team == TeamSide.Attacker)
                {
                    world.Units[i].IsAlive = true;
                    world.Units[i].IsMoving = false;
                    world.Units[i].CurrentNodeId = GreyboxSector01MapFactory.NodeAttackerRepair;
                    world.Units[i].Position = repairPos;
                    world.Units[i].Energy = 90f;
                    world.Units[i].LastDamagedTime = -100f;
                }
            }
            world.Tick(0.05f);
            Assert.AreEqual(TempoLevel.ProbeRegroup, cmd.Tempo, "Recovered squad in EmergencyRetreat must auto-transition to ProbeRegroup.");
        }

        [Test]
        public void BarrierSlot_BlocksEdgeAndLineOfSightUntilDestroyed()
        {
            var graph = GreyboxSector01MapFactory.Create();
            Assert.IsTrue(graph.HasLineOfSight(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA));

            var barrier = graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA);
            barrier.Activate(TeamSide.Defender, ownerUnitId: 8, hp: 50f, duration: 10f);

            Assert.IsFalse(graph.HasLineOfSight(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA),
                "Active barrier must sever direct fire LOS between Choke A and Capture A.");
            Assert.IsTrue(graph.HasLineOfSight(GreyboxSector01MapFactory.NodeHighGroundA, GreyboxSector01MapFactory.NodeChokeA),
                "High Ground (4m) should still have line of sight over ground-level energy barriers (3.6m).");
            Assert.IsTrue(graph.TryGetNextStep(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA, false, out int nextStep, out _, out _));
            Assert.AreNotEqual(GreyboxSector01MapFactory.NodeCaptureA, nextStep,
                "Pathfinding must detour around active Choke A barrier instead of walking straight through it.");

            barrier.Deactivate();
            Assert.IsTrue(graph.HasLineOfSight(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA));
            Assert.IsTrue(graph.TryGetNextStep(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA, false, out nextStep, out _, out _));
            Assert.AreEqual(GreyboxSector01MapFactory.NodeCaptureA, nextStep);
        }

        [Test]
        public void Airdrop_SkirmisherCarriesBatteryAndDeliversToLowEnergyAlly()
        {
            var world = new SimWorld(seed: 515);
            world.EnableDefenderCoachAI = false;

            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var skirmisher = FindUnit(world, TeamSide.Attacker, DesignDirection.Skirmisher);
            assault.IsMoving = false;
            assault.Energy = 20f;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            assault.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;

            skirmisher.IsMoving = false;
            skirmisher.CurrentNodeId = GreyboxSector01MapFactory.NodeAirdropCenter;
            skirmisher.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeAirdropCenter).Position;

            // Force available EnergyBattery airdrop
            world.Airdrop.State.Phase = AirdropPhase.Available;
            world.Airdrop.State.ItemType = AirdropItemType.EnergyBattery;
            world.Airdrop.State.NodeId = GreyboxSector01MapFactory.NodeAirdropCenter;
            world.Airdrop.State.CountdownTimer = 20f;

            Assert.IsTrue(world.Airdrop.TryPickup(skirmisher, world.MatchTime, world.Units, world.Config, world.Events, null));
            Assert.AreEqual(AirdropPhase.Carried, world.Airdrop.State.Phase, "Skirmisher should carry EnergyBattery to needy frontline ally.");
            Assert.AreEqual(AirdropItemType.EnergyBattery, skirmisher.CarriedAirdrop);

            // Move skirmisher next to assault and deliver
            skirmisher.CurrentNodeId = assault.CurrentNodeId;
            skirmisher.Position = assault.Position + new SimVec3(1f, 0f, 0f);
            Assert.IsTrue(world.Airdrop.TryDeliverCarriedItem(skirmisher, world.MatchTime, world.Units, world.Config, world.Events));
            Assert.Greater(assault.Energy, 60f, "Delivered EnergyBattery should restore substantial energy to needy ally.");
            Assert.AreEqual(AirdropItemType.None, skirmisher.CarriedAirdrop);
        }

        [Test]
        public void MeleeCombat_AssaultClosesInAndExecutesMeleeSlashes()
        {
            var world = new SimWorld(seed: 616);
            world.EnableDefenderCoachAI = false;

            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var enemySupport = FindUnit(world, TeamSide.Defender, DesignDirection.Support);

            assault.IsMoving = false;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            assault.Position = new SimVec3(-18f, 0f, 6f);
            assault.Energy = 100f;

            enemySupport.IsMoving = false;
            enemySupport.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            enemySupport.Position = new SimVec3(-18f, 0f, 15f); // 9m away -> Assault should dash into melee
            enemySupport.Energy = 100f;

            // Keep other units idle far away so this 1v1 melee close-in is isolated
            for (int i = 0; i < world.Units.Count; i++)
            {
                if (world.Units[i].UnitId != assault.UnitId && world.Units[i].UnitId != enemySupport.UnitId)
                {
                    world.Units[i].IsAlive = false;
                    world.Units[i].RespawnTimer = 999f;
                }
            }

            world.RunAiDecisionPass();
            for (int i = 0; i < 120; i++) // 6s sim time
            {
                world.Tick(0.05f);
            }

            Assert.Greater(assault.Stats.MeleeHitsLanded, 0,
                "Assault should close into melee range and execute melee slashes rather than only shooting from afar.");
        }

        [Test]
        public void SafeRetreat_LowEnergyUnitDisengagesAndRecoversAtRepair()
        {
            var world = new SimWorld(seed: 717);
            world.EnableDefenderCoachAI = false;

            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            assault.IsMoving = false;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            assault.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;
            assault.Energy = 24f; // Below 36% caution threshold

            world.RunAiDecisionPass();
            Assert.IsTrue(assault.WasRetreatingToRepair && assault.IsRetreating,
                "Low-energy unit below caution threshold must decisively disengage to Repair Station.");

            // Tick 16 seconds -> should safely reach repair station and recover above 70% before re-engaging
            float maxEnergyRecovered = 0f;
            for (int i = 0; i < 320; i++)
            {
                world.Tick(0.05f);
                if (assault.EnergyPercent > maxEnergyRecovered)
                {
                    maxEnergyRecovered = assault.EnergyPercent;
                }
            }

            Assert.IsTrue(assault.IsAlive, "Retreating unit should survive disengagement.");
            Assert.GreaterOrEqual(assault.Stats.SuccessfulRetreats, 1,
                "Retreating unit should complete recovery at Repair Station.");
            Assert.GreaterOrEqual(maxEnergyRecovered, 70f,
                "Retreating unit should reach Repair Station and recover above resume threshold.");
        }

        [Test]
        public void ThreatAvoidance_UnitPerformsJetDodgeUnderFocusFire()
        {
            var world = new SimWorld(seed: 818);
            world.EnableDefenderCoachAI = false;

            var skirmisher = FindUnit(world, TeamSide.Attacker, DesignDirection.Skirmisher);
            skirmisher.IsMoving = false;
            skirmisher.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            skirmisher.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;
            skirmisher.Energy = 80f;
            skirmisher.RecentDamageTaken = 16f;
            skirmisher.IncomingAttackersCount = 2;

            world.RunAiDecisionPass();
            Assert.Greater(skirmisher.Stats.DodgesPerformed, 0,
                "Unit under heavy focus fire must execute active Jet-Dodge sidestep instead of standing still.");
            Assert.IsTrue(skirmisher.IsDodging, "Jet-dodge should grant active evasion window.");
        }

        [Test]
        public void SquadSize_DefaultMatchIsFull5v5WithAllFiveArchetypes()
        {
            var world = new SimWorld(seed: 909);
            Assert.AreEqual(10, world.Units.Count, "Default match must spawn 5v5 (10 units).");

            var atkDirs = new HashSet<DesignDirection>();
            var defDirs = new HashSet<DesignDirection>();
            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                if (u.Team == TeamSide.Attacker) atkDirs.Add(u.Spec.Direction);
                else if (u.Team == TeamSide.Defender) defDirs.Add(u.Spec.Direction);
            }

            Assert.AreEqual(5, atkDirs.Count, "Attacker 5v5 squad must contain all 5 archetypes.");
            Assert.AreEqual(5, defDirs.Count, "Defender 5v5 squad must contain all 5 archetypes.");
            Assert.AreEqual(30, world.Config.AttackerStartingTickets, "5v5 default starting tickets should be 30.");
        }

        [Test]
        public void FocusFireCounter_TracksDistinctAttackersNotSingleFastShooter()
        {
            var bus = new SimEventBus();
            var shooter1 = MakeUnit(1, TeamSide.Attacker, PrototypeRosterFactory.CreateSkirmisher(), new SimVec3(0f, 0f, 0f));
            var shooter2 = MakeUnit(2, TeamSide.Attacker, PrototypeRosterFactory.CreateAssault(), new SimVec3(2f, 0f, 0f));
            var target = MakeUnit(6, TeamSide.Defender, PrototypeRosterFactory.CreateBastion(), new SimVec3(0f, 0f, 5f));

            // Same shooter hits 3 times -> IncomingAttackersCount stays 1
            for (int i = 0; i < 3; i++)
            {
                CombatResolver.ApplyEnergyDamage(shooter1, target, 3f, i * 0.5f, bus, out _);
            }
            Assert.AreEqual(1, target.IncomingAttackersCount, "Repeated hits from one shooter must not inflate distinct attacker count.");

            // Second distinct attacker hits -> IncomingAttackersCount rises to 2
            CombatResolver.ApplyEnergyDamage(shooter2, target, 3f, 1.0f, bus, out _);
            Assert.AreEqual(2, target.IncomingAttackersCount, "Two distinct attackers must yield IncomingAttackersCount == 2.");
        }

        [Test]
        public void AssaultBurstDash_AppliesAoeSplashAndRespectsElevation()
        {
            var world = new SimWorld(seed: 1010);
            world.EnableDefenderCoachAI = false;

            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var def1 = FindUnit(world, TeamSide.Defender, DesignDirection.Skirmisher);
            var def2 = FindUnit(world, TeamSide.Defender, DesignDirection.Commander);
            var defHigh = FindUnit(world, TeamSide.Defender, DesignDirection.Support);

            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                if (u != assault && u != def1 && u != def2 && u != defHigh)
                {
                    u.IsAlive = false;
                    u.RespawnTimer = 999f;
                }
            }

            assault.IsMoving = false;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            assault.Position = new SimVec3(-18f, 0f, 2f);
            assault.Energy = 100f;

            def1.IsMoving = false;
            def1.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            def1.Position = new SimVec3(-18f, 0f, 9f);
            def1.Energy = 100f;

            def2.IsMoving = false;
            def2.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            def2.Position = new SimVec3(-15.5f, 0f, 9.5f); // Within 5.5m AoE splash
            def2.Energy = 100f;

            defHigh.IsMoving = false;
            defHigh.CurrentNodeId = GreyboxSector01MapFactory.NodeHighGroundA;
            defHigh.Position = new SimVec3(-17f, 4.0f, 10f); // Elevated 4m high ground -> unreachable by Assault
            defHigh.Energy = 100f;
            defHigh.EmpSilencedTimer = 5f;

            world.RunAiDecisionPass();
            world.Tick(0.05f);

            Assert.Less(def1.Energy, 100f, "Primary dash target should take burst damage.");
            Assert.Less(def2.Energy, 100f, "Nearby grounded enemy within 5.5m radius should take AoE slash splash.");
            Assert.Less(defHigh.LastDamagedTime, 0f, "Elevated target above 2.2m must not take damage from ground Assault dash splash.");
            Assert.AreEqual(100f, defHigh.Energy, 0.01f, "Elevated target above 2.2m must not be hit by ground Assault dash splash.");
        }

        [Test]
        public void MeleePursuit_RespectsActiveBarrierAndReleasesCoverSlot()
        {
            var world = new SimWorld(seed: 1111);
            world.EnableDefenderCoachAI = false;

            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var defSupport = FindUnit(world, TeamSide.Defender, DesignDirection.Support);
            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                if (u != assault && u != defSupport)
                {
                    u.IsAlive = false;
                    u.RespawnTimer = 999f;
                }
            }

            assault.IsMoving = false;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            assault.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;
            assault.IsClosingForMelee = true;
            assault.MeleeTargetUnitId = defSupport.UnitId;
            var oldSlot = world.Graph.ReserveSlot(GreyboxSector01MapFactory.NodeChokeA, assault.UnitId, new SimVec3(0f, 0f, 1f));
            assault.AssignedSlotId = oldSlot.SlotId;

            defSupport.IsMoving = false;
            defSupport.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            defSupport.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeCaptureA).Position;

            // Activate Choke A barrier separating Assault and Support
            var barrier = world.Graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA);
            barrier.Activate(TeamSide.Defender, ownerUnitId: 99, hp: 50f, duration: 10f);

            world.Tick(0.05f);
            Assert.IsFalse(assault.IsClosingForMelee, "Melee pursuit must abort direct straight-line charge when blocked by an active barrier.");

            // Check CoverSlot release when entering CloseInForMelee
            barrier.Deactivate();
            world.RunAiDecisionPass();
            if (assault.IsClosingForMelee)
            {
                Assert.AreEqual(-1, assault.AssignedSlotId, "Entering melee pursuit must release previous CoverSlot.");
            }
        }

        [Test]
        public void CapturePoint_DiminishingReturnsAndOwnerDecay()
        {
            var world = new SimWorld(seed: 1212);
            world.EnableDefenderCoachAI = false;

            // Keep all units out of Capture A initially, except test attackers
            var capAPos = world.Graph.GetNode(GreyboxSector01MapFactory.NodeCaptureA).Position;
            for (int i = 0; i < world.Units.Count; i++)
            {
                world.Units[i].IsAlive = false;
                world.Units[i].RespawnTimer = 999f;
            }

            // 1 attacker for 1s -> +4.5%
            var atk1 = world.Units[0];
            atk1.IsAlive = true;
            atk1.IsMoving = false;
            atk1.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            atk1.Position = capAPos;
            world.Tick(0.5f);
            float singleGain = world.PointA.AttackerProgress;

            // Reset & test 4 attackers -> diminishing returns (2.5x, not 4.0x!)
            world.PointA.AttackerProgress = 0f;
            for (int i = 0; i < 4; i++)
            {
                world.Units[i].IsAlive = true;
                world.Units[i].IsMoving = false;
                world.Units[i].CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
                world.Units[i].Position = capAPos + new SimVec3(i * 0.5f, 0f, 0f);
            }
            world.Tick(0.5f);
            float quadGain = world.PointA.AttackerProgress;
            Assert.Less(quadGain, singleGain * 3.0f, "4 attackers must cap with diminishing returns (<3x single rate).");
            Assert.Greater(quadGain, singleGain * 2.0f, "4 attackers must still cap substantially faster than 1 attacker.");

            // Unoccupied partial progress must decay back toward Defender owner (0%)
            for (int i = 0; i < 4; i++)
            {
                world.Units[i].IsAlive = false;
            }
            float beforeDecay = world.PointA.AttackerProgress;
            world.Tick(1.0f);
            Assert.Less(world.PointA.AttackerProgress, beforeDecay, "Unoccupied partially capped point must decay toward current owner.");
        }

        [Test]
        public void CommanderBarrier_DoesNotTrapOwnFullPushAndCoversRetreat()
        {
            var world = new SimWorld(seed: 1313);
            world.EnableDefenderCoachAI = false;

            var commander = FindUnit(world, TeamSide.Attacker, DesignDirection.Commander);
            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var bastion = FindUnit(world, TeamSide.Attacker, DesignDirection.Bastion);
            var defBastion = FindUnit(world, TeamSide.Defender, DesignDirection.Bastion);

            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                if (u != commander && u != assault && u != bastion && u != defBastion)
                {
                    u.IsAlive = false;
                    u.RespawnTimer = 999f;
                }
            }

            // All attackers healthy and staging at Choke A during FullPush -> Commander must NOT drop BarrierChokeA in front of them
            world.AttackerCommands.TrySetTempo(TempoLevel.FullPush, world.Config, world.Units);
            commander.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            commander.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            assault.Position = commander.Position + new SimVec3(1f, 0f, 0f);
            bastion.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            bastion.Position = commander.Position + new SimVec3(-1f, 0f, 0f);

            defBastion.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            defBastion.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeCaptureA).Position;

            world.RunAiDecisionPass();
            Assert.IsFalse(world.Graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA).IsActive,
                "Commander must not block Choke A with a barrier during own healthy FullPush.");

            // Now drop Assault energy low and trigger EmergencyRetreat -> Commander should deploy Choke A barrier to shield retreat
            assault.Energy = 25f;
            world.AttackerCommands.TrySetTempo(TempoLevel.EmergencyRetreat, world.Config, world.Units);
            world.RunAiDecisionPass();
            Assert.IsTrue(world.Graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA).IsActive,
                "Commander should deploy Choke A barrier to cover low-energy allies during EmergencyRetreat.");
        }

        [Test]
        public void HeadlessMatchSmokeTest_Full5v5SimulationRunsCleanly()
        {
            var world = new SimWorld(seed: 4242);
            world.EnableAttackerCoachAI = true;
            world.EnableDefenderCoachAI = true;

            int shots = 0;
            int meleeSlashes = 0;
            int dodges = 0;
            int skills = 0;
            int barriers = 0;
            int airdrops = 0;
            int ejections = 0;
            var batch = new List<SimEvent>(64);

            for (int step = 0; step < 3600 && !world.IsMatchOver; step++) // Up to 180s sim time
            {
                world.Tick(0.05f);
                world.Events.DrainTo(batch);
                for (int i = 0; i < batch.Count; i++)
                {
                    switch (batch[i].Type)
                    {
                        case SimEventType.ShotFired: shots++; break;
                        case SimEventType.MeleeSlash: meleeSlashes++; break;
                        case SimEventType.UnitDodged: dodges++; break;
                        case SimEventType.SkillTriggered: skills++; break;
                        case SimEventType.BarrierSpawned: barriers++; break;
                        case SimEventType.AirdropSpawned: airdrops++; break;
                        case SimEventType.UnitEjected: ejections++; break;
                    }
                }
            }

            int totalRetreats = 0;
            for (int i = 0; i < world.Units.Count; i++) totalRetreats += world.Units[i].Stats.SuccessfulRetreats;

            Assert.AreEqual(10, world.Units.Count, "Smoke test must run full 5v5 (10 units).");
            Assert.Greater(shots, 60, "5v5 greybox simulation should produce sustained firefights.");
            Assert.Greater(meleeSlashes, 12, "Melee-capable units should close in and land regular melee slashes (D-004).");
            Assert.Greater(dodges, 6, "Units under threat should actively jet-dodge (D-004).");
            Assert.GreaterOrEqual(totalRetreats, 2, "Low-energy units should safely retreat and recover at repair stations (D-004).");
            Assert.Greater(skills, 6, "AI units should autonomously cast active skills.");
            Assert.GreaterOrEqual(airdrops, 2, "Airdrop system should spawn supplies on schedule.");
            Assert.GreaterOrEqual(barriers, 1, "Commander AI should autonomously deploy energy barriers.");
            for (int i = 0; i < world.Units.Count; i++)
            {
                Assert.IsFalse(float.IsNaN(world.Units[i].Energy), "Unit energy must never become NaN.");
                Assert.IsFalse(float.IsNaN(world.Units[i].Position.X), "Unit position must never become NaN.");
            }
        }

        [Test]
        public void EmotionAndInspire_RisesInCombatDecaysWhenStagnantAndInspiresAtFull()
        {
            var world = new SimWorld(seed: 2001);
            world.EnableDefenderCoachAI = false;
            var assault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var bastion = FindUnit(world, TeamSide.Attacker, DesignDirection.Bastion);

            // Isolate units so no stray combat alters timers
            for (int i = 0; i < world.Units.Count; i++)
            {
                if (world.Units[i].Team == TeamSide.Defender)
                {
                    world.Units[i].IsAlive = false;
                    world.Units[i].RespawnTimer = 999f;
                }
            }

            Assert.AreEqual(0f, assault.Emotion, 0.01f);
            Assert.IsFalse(world.TryInspireUnit(TeamSide.Attacker, assault.UnitId), "Cannot inspire before emotion reaches 100.");

            // Simulate active combat activity -> emotion rises
            assault.LastCombatActivityTime = world.MatchTime;
            for (int i = 0; i < 40; i++)
            {
                assault.LastCombatActivityTime = world.MatchTime;
                world.Tick(0.05f);
            }
            float afterCombat = assault.Emotion;
            Assert.Greater(afterCombat, 6f, "Emotion should rise continuously during active combat.");

            // Wait past active tail (1.35s) + grace period (3.5s) and verify stagnant decay
            for (int i = 0; i < 40; i++) world.Tick(0.05f); // 2.0s lull
            float peakAtLull = assault.Emotion;
            for (int i = 0; i < 120; i++) world.Tick(0.05f); // 6.0s more idle
            Assert.Less(assault.Emotion, peakAtLull, "Emotion should decay slowly when stagnant past grace period.");

            // Fill Bastion emotion to 100 -> single-button Inspire grants inspired state + tank shield
            world.AddEmotion(bastion, 120f);
            Assert.IsTrue(bastion.IsEmotionFull);
            Assert.IsTrue(world.TryInspireUnit(TeamSide.Attacker, bastion.UnitId));
            Assert.AreEqual(0f, bastion.Emotion, 0.01f);
            Assert.IsTrue(bastion.IsInspired);
            Assert.Greater(bastion.Shield, 15f, "Inspired Bastion should automatically receive temporary shield.");
            Assert.AreEqual(1, bastion.Stats.TimesInspired);
            Assert.IsFalse(world.TryInspireUnit(TeamSide.Attacker, bastion.UnitId), "Cannot double-inspire while already inspired.");
        }

        [Test]
        public void TacticalCards_DealPlayAndAirdropOverflowWork()
        {
            var world = new SimWorld(seed: 2002);
            world.EnableDefenderCoachAI = false;

            // Starter cards capped at MaxStarterCards (2)
            world.DealStarterCards(TeamSide.Attacker, new[]
            {
                TacticalCardType.EmergencyBarrier,
                TacticalCardType.EmpGrenade,
                TacticalCardType.SmokeScreen
            });
            Assert.AreEqual(2, world.AttackerCommands.CardHand.Count, "Starter cards must be capped at MaxStarterCards (2).");

            // 1. EmergencyBarrier card activates barrier slot
            int barrierCardId = world.AttackerCommands.CardHand[0].InstanceId;
            var chokePos = world.Graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA).Center;
            Assert.IsTrue(world.TryPlayCard(TeamSide.Attacker, barrierCardId, chokePos));
            Assert.IsTrue(world.Graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA).IsActive);

            // 2. EmpGrenade drains energy, silences, breaks siege & applies armor break
            var defBastion = FindUnit(world, TeamSide.Defender, DesignDirection.Bastion);
            defBastion.IsSieged = true;
            defBastion.SiegeTimer = 5f;
            defBastion.Energy = 90f;
            int empCardId = world.AttackerCommands.CardHand[0].InstanceId;
            Assert.IsTrue(world.TryPlayCard(TeamSide.Attacker, empCardId, defBastion.Position));
            Assert.Less(defBastion.Energy, 80f);
            Assert.IsFalse(defBastion.IsSieged, "EMP card must interrupt Bastion siege.");
            Assert.Greater(defBastion.EmpSilencedTimer, 1f);
            Assert.Greater(defBastion.ArmorBreakMarkTimer, 1f);

            // 3. SmokeScreen blocks LOS across node
            world.Graph.GetBarrier(GreyboxSector01MapFactory.BarrierChokeA).Deactivate();
            Assert.IsTrue(world.Graph.HasLineOfSight(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA));
            Assert.IsTrue(world.AttackerCommands.TryAddCard(TacticalCardType.SmokeScreen, 4, out var smokeCard));
            Assert.IsTrue(world.TryPlayCard(TeamSide.Attacker, smokeCard.InstanceId, SimVec3.Zero, targetNodeId: GreyboxSector01MapFactory.NodeChokeA));
            Assert.IsFalse(world.Graph.HasLineOfSight(GreyboxSector01MapFactory.NodeChokeA, GreyboxSector01MapFactory.NodeCaptureA),
                "Active smoke screen must sever ranged LOS through the smoked node.");

            // 4. EnergyBattery restores energy, grants shield (absorbs damage first) & adds emotion
            var atkAssault = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            atkAssault.Energy = 35f;
            atkAssault.Emotion = 10f;
            Assert.IsTrue(world.AttackerCommands.TryAddCard(TacticalCardType.EnergyBattery, 4, out var batCard));
            Assert.IsTrue(world.TryPlayCard(TeamSide.Attacker, batCard.InstanceId, atkAssault.Position, targetUnitId: atkAssault.UnitId));
            Assert.GreaterOrEqual(atkAssault.Energy, 74f);
            Assert.Greater(atkAssault.Shield, 10f);
            Assert.Greater(atkAssault.Emotion, 25f);

            float energyBeforeHit = atkAssault.Energy;
            CombatResolver.ApplyEnergyDamage(defBastion, atkAssault, 10f, world.MatchTime, world.Events, out _);
            Assert.AreEqual(energyBeforeHit, atkAssault.Energy, 0.01f, "Shield should absorb incoming damage before deducting energy.");

            // 5. Hand full (4) overflow on airdrop pickup grants team energy & emotion instead of losing reward
            world.AttackerCommands.CardHand.Clear();
            for (int i = 0; i < 4; i++)
            {
                Assert.IsTrue(world.AttackerCommands.TryAddCard(TacticalCardType.SmokeScreen, 4, out _));
            }
            Assert.IsFalse(world.AttackerCommands.TryAddCard(TacticalCardType.EmpGrenade, 4, out _), "Hand must reject 5th card.");

            atkAssault.Energy = 50f;
            atkAssault.Emotion = 0f;
            atkAssault.IsMoving = false;
            atkAssault.CurrentNodeId = GreyboxSector01MapFactory.NodeAirdropCenter;
            atkAssault.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeAirdropCenter).Position;
            world.Airdrop.State.Phase = AirdropPhase.Available;
            world.Airdrop.State.NodeId = GreyboxSector01MapFactory.NodeAirdropCenter;
            world.Airdrop.State.IsBuffDrop = false;
            world.Airdrop.State.PendingCardType = TacticalCardType.EmpGrenade;
            world.Airdrop.State.CountdownTimer = 20f;
            world.Tick(0.05f);
            Assert.AreEqual(4, world.AttackerCommands.CardHand.Count);
            Assert.Greater(atkAssault.Energy, 58f, "Overflow card drop must convert to team energy bonus.");
            Assert.Greater(atkAssault.Emotion, 12f, "Overflow card drop must convert to team emotion bonus.");
        }

        [Test]
        public void Crossfire_OutnumberingAmplifiesDamageAndBreaksCover()
        {
            var graph = GreyboxSector01MapFactory.Create();
            var cfg = new SimBalanceConfig();

            var shooter = MakeUnit(1, TeamSide.Attacker, PrototypeRosterFactory.CreateBastion(), new SimVec3(-16f, 0f, -11f));
            var target = MakeUnit(6, TeamSide.Defender, PrototypeRosterFactory.CreateAssault(), new SimVec3(-18f, 0f, 9f));
            target.Forward = new SimVec3(0f, 0f, -1f);
            var slot = graph.ReserveSlot(GreyboxSector01MapFactory.NodeCaptureA, target.UnitId, new SimVec3(0f, 0f, -1f));
            target.AssignedSlotId = slot.SlotId;
            target.Position = slot.Position;

            target.IncomingAttackersCount = 1;
            float dmg1 = CombatResolver.ComputeDamage(shooter, target, 20f, graph, cfg).FinalDamage;

            target.IncomingAttackersCount = 2;
            float dmg2 = CombatResolver.ComputeDamage(shooter, target, 20f, graph, cfg).FinalDamage;

            target.IncomingAttackersCount = 3;
            float dmg3 = CombatResolver.ComputeDamage(shooter, target, 20f, graph, cfg).FinalDamage;

            Assert.Greater(dmg2, dmg1 * 1.12f, "2 distinct attackers should trigger crossfire damage & evasion penalty.");
            Assert.Greater(dmg3, dmg2 * 1.10f, "3+ distinct attackers should further amplify damage and break cover.");
        }

        [Test]
        public void PlaybookAndMarking_LureAmbushSpringsAndMarkingResolvesCleanly()
        {
            var world = new SimWorld(seed: 2003);
            world.EnableDefenderCoachAI = false;

            // Configure Defender for LureAndAmbush at A (Bait pokes Choke A, kills inside Capture A)
            world.DefenderCommands.TrySetFocus(StrategicFocus.FocusA);
            var defSkirm = FindUnit(world, TeamSide.Defender, DesignDirection.Skirmisher);
            var defAssault = FindUnit(world, TeamSide.Defender, DesignDirection.Assault);
            var defBastion = FindUnit(world, TeamSide.Defender, DesignDirection.Bastion);
            defSkirm.TacticalGroupId = 1;
            defAssault.TacticalGroupId = 0;
            defBastion.TacticalGroupId = 0;
            world.DefenderCommands.GroupARole = GroupRole.FlankAmbush;
            world.DefenderCommands.GroupBRole = GroupRole.LureBait;
            world.DefenderCommands.SetMainTactic(MainTactic.LureAndAmbush);

            // Place bait at Choke A so Setup transitions straight into Pull, and put 2 attackers inside Capture A trap zone
            defSkirm.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            defSkirm.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;

            var atk1 = FindUnit(world, TeamSide.Attacker, DesignDirection.Assault);
            var atk2 = FindUnit(world, TeamSide.Attacker, DesignDirection.Skirmisher);
            var capAPos = world.Graph.GetNode(GreyboxSector01MapFactory.NodeCaptureA).Position;
            atk1.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            atk1.Position = capAPos;
            atk2.CurrentNodeId = GreyboxSector01MapFactory.NodeCaptureA;
            atk2.Position = capAPos + new SimVec3(2f, 0f, 0f);

            bool sawSpring = false;
            for (int i = 0; i < 20; i++)
            {
                world.Tick(0.05f);
                if (world.DefenderCommands.ActivePlaybookPhase == (int)PlaybookPhase.Spring)
                {
                    sawSpring = true;
                    break;
                }
            }

            Assert.IsTrue(sawSpring, "LureAndAmbush director must spring when 2+ enemies enter the kill zone.");
            Assert.Greater(atk1.AmbushExposedTimer, 0f, "Enemies caught in ambush spring should receive AmbushExposed debuff.");

            // Test man-marking directive propagation & safe resolution
            world.DefenderCommands.SetMarkingTarget(defAssault.SquadIndex, atk2.UnitId);
            var dir = CommandPriorityResolver.Resolve(defAssault, world.DefenderCommands, world.Graph, world.Config, false);
            Assert.AreEqual(atk2.UnitId, dir.MarkedEnemyUnitId, "Man-marking target must propagate into EffectiveDirective.");
        }

        private static UnitState FindUnit(SimWorld world, TeamSide team, DesignDirection direction)
        {
            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                if (u.Team == team && u.Spec.Direction == direction) return u;
            }
            return null;
        }

        private static UnitState MakeUnit(int id, TeamSide team, UnitSpec spec, SimVec3 pos)
        {
            return new UnitState
            {
                UnitId = id,
                Team = team,
                Spec = spec,
                Personality = spec.DefaultPersonality,
                MaxEnergy = 100f,
                Energy = 100f,
                IsAlive = true,
                Position = pos,
                Forward = team == TeamSide.Attacker ? new SimVec3(0f, 0f, 1f) : new SimVec3(0f, 0f, -1f),
                SkillCooldowns = new float[spec.Skills.Length]
            };
        }
    }
}
