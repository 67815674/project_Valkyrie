using System.Collections.Generic;
using NUnit.Framework;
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

            var attacker = world.Units[0];
            var defender = world.Units[4];
            Assert.AreEqual(TeamSide.Attacker, attacker.Team);
            Assert.AreEqual(TeamSide.Defender, defender.Team);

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
            var skirmisher = world.Units[1]; // Valk-02 Skirmisher
            var assault = world.Units[0];    // Valk-01 Assault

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
            cmd.TriggerSynergyWindow(targetUnitId: world.Units[4].UnitId, world.Config);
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

            var assault = world.Units[0];
            var skirmisher = world.Units[1];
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

            var assault = world.Units[0]; // Valk-01 Assault
            var enemySupport = world.Units[6]; // Defender Support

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

            var assault = world.Units[0];
            assault.IsMoving = false;
            assault.CurrentNodeId = GreyboxSector01MapFactory.NodeChokeA;
            assault.Position = world.Graph.GetNode(GreyboxSector01MapFactory.NodeChokeA).Position;
            assault.Energy = 24f; // Below 36% caution threshold

            world.RunAiDecisionPass();
            Assert.IsTrue(assault.WasRetreatingToRepair && assault.IsRetreating,
                "Low-energy unit below caution threshold must decisively disengage to Repair Station.");

            // Tick 16 seconds -> should safely reach repair station and recover above 70%
            for (int i = 0; i < 320; i++)
            {
                world.Tick(0.05f);
            }

            Assert.IsTrue(assault.IsAlive, "Retreating unit should survive disengagement.");
            Assert.GreaterOrEqual(assault.EnergyPercent, 70f,
                "Retreating unit should reach Repair Station and recover above resume threshold.");
        }

        [Test]
        public void ThreatAvoidance_UnitPerformsJetDodgeUnderFocusFire()
        {
            var world = new SimWorld(seed: 818);
            world.EnableDefenderCoachAI = false;

            var skirmisher = world.Units[1];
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
        public void HeadlessMatchSmokeTest_Full4v4SimulationRunsCleanly()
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

            Assert.Greater(shots, 50, "4v4 greybox simulation should produce sustained firefights.");
            Assert.Greater(meleeSlashes, 10, "Melee-capable units should close in and land regular melee slashes (D-004).");
            Assert.Greater(dodges, 5, "Units under threat should actively jet-dodge (D-004).");
            Assert.GreaterOrEqual(totalRetreats, 2, "Low-energy units should safely retreat and recover at repair stations (D-004).");
            Assert.Greater(skills, 5, "AI units should autonomously cast active skills.");
            Assert.GreaterOrEqual(airdrops, 2, "Airdrop system should spawn supplies on schedule.");
            Assert.GreaterOrEqual(barriers, 1, "Commander AI should autonomously deploy energy barriers.");
            for (int i = 0; i < world.Units.Count; i++)
            {
                Assert.IsFalse(float.IsNaN(world.Units[i].Energy), "Unit energy must never become NaN.");
                Assert.IsFalse(float.IsNaN(world.Units[i].Position.X), "Unit position must never become NaN.");
            }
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
