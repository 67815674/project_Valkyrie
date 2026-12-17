using System;
using Valkyrie.Simulation.Core;

namespace Valkyrie.Simulation.Map
{
    /// <summary>
    /// Canonical single-sector dual-point (A / B) greybox arena layout.
    /// Shared identically by pure C# tests, headless simulation, and the Unity 3D GreyboxArenaBuilder.
    /// Coordinate frame: X = Left(-)/Right(+), Y = Elevation, Z = Attacker South(-) -> Defender North(+).
    /// </summary>
    public static class GreyboxSector01MapFactory
    {
        public const int NodeAttackerRepair = 1;
        public const int NodeDefenderRepair = 2;
        public const int NodeChokeA = 3;
        public const int NodeChokeB = 4;
        public const int NodeMidBuffer = 5;
        public const int NodeCaptureA = 6;
        public const int NodeCaptureB = 7;
        public const int NodeHighGroundA = 8;
        public const int NodeHighGroundB = 9;
        public const int NodeFlankWest = 10;
        public const int NodeFlankEast = 11;
        public const int NodeAirdropCenter = 12;

        public const int BarrierChokeA = 101;
        public const int BarrierChokeB = 102;
        public const int BarrierMidPass = 103;
        public const int BarrierFlankWest = 104;
        public const int BarrierFlankEast = 105;

        public static TacticalGraph Create()
        {
            var g = new TacticalGraph();
            int nextSlotId = 1000;

            void AddRingSlots(TacticalNode node, int count, float ringRadius, float coverReduction, SimVec3 defaultFacing)
            {
                for (int i = 0; i < count; i++)
                {
                    float angle = (float)(i * Math.PI * 2.0 / count) + 0.35f;
                    var offset = new SimVec3((float)Math.Cos(angle) * ringRadius, 0f, (float)Math.Sin(angle) * ringRadius);
                    var facing = count >= 4 ? new SimVec3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle)) : defaultFacing;
                    g.AddCoverSlot(nextSlotId++, node.NodeId, node.Position + offset, facing, coverReduction);
                }
            }

            // 1. Rear Repair Stations (safe rear recovery, scaled for 5v5)
            var atkRepair = g.AddNode(NodeAttackerRepair, "攻方维修点", NodeType.RepairStation, new SimVec3(0f, 0f, -34f), 6.5f, TeamSide.Attacker);
            AddRingSlots(atkRepair, 6, 3.4f, 0.35f, new SimVec3(0f, 0f, 1f));

            var defRepair = g.AddNode(NodeDefenderRepair, "守方维修点", NodeType.RepairStation, new SimVec3(0f, 0f, 34f), 6.5f, TeamSide.Defender);
            AddRingSlots(defRepair, 6, 3.4f, 0.35f, new SimVec3(0f, 0f, -1f));

            // 2. Front Choke Points (primary frontline clash)
            var chokeA = g.AddNode(NodeChokeA, "A路咽喉口", NodeType.Choke, new SimVec3(-16f, 0f, -11f), 5.0f);
            AddRingSlots(chokeA, 6, 3.0f, 0.32f, new SimVec3(0f, 0f, 1f));

            var chokeB = g.AddNode(NodeChokeB, "B路咽喉口", NodeType.Choke, new SimVec3(16f, 0f, -11f), 5.0f);
            AddRingSlots(chokeB, 6, 3.0f, 0.32f, new SimVec3(0f, 0f, 1f));

            var midBuffer = g.AddNode(NodeMidBuffer, "中路衔接道", NodeType.Choke, new SimVec3(0f, 0f, -14f), 4.5f);
            AddRingSlots(midBuffer, 5, 2.6f, 0.25f, new SimVec3(0f, 0f, 1f));

            // 3. Core Capture Points A & B
            var capA = g.AddNode(NodeCaptureA, "据点 A", NodeType.CaptureA, new SimVec3(-18f, 0f, 9f), 7.5f);
            AddRingSlots(capA, 8, 4.5f, 0.22f, new SimVec3(0f, 0f, -1f));

            var capB = g.AddNode(NodeCaptureB, "据点 B", NodeType.CaptureB, new SimVec3(18f, 0f, 9f), 7.5f);
            AddRingSlots(capB, 8, 4.5f, 0.22f, new SimVec3(0f, 0f, -1f));

            // 4. Elevated High Grounds overlooking A & B
            var hgA = g.AddNode(NodeHighGroundA, "西侧制高点", NodeType.HighGround, new SimVec3(-10f, 4.0f, 18f), 4.5f);
            AddRingSlots(hgA, 5, 2.4f, 0.34f, new SimVec3(-0.4f, 0f, -0.9f));

            var hgB = g.AddNode(NodeHighGroundB, "东侧制高点", NodeType.HighGround, new SimVec3(10f, 4.0f, 18f), 4.5f);
            AddRingSlots(hgB, 5, 2.4f, 0.34f, new SimVec3(0.4f, 0f, -0.9f));

            // 5. Outer Flank Routes (bypass front chokes)
            var flankW = g.AddNode(NodeFlankWest, "西翼绕后道", NodeType.Flank, new SimVec3(-32f, 0f, -1f), 4.5f);
            AddRingSlots(flankW, 5, 2.4f, 0.28f, new SimVec3(1f, 0f, 0f));

            var flankE = g.AddNode(NodeFlankEast, "东翼绕后道", NodeType.Flank, new SimVec3(32f, 0f, -1f), 4.5f);
            AddRingSlots(flankE, 5, 2.4f, 0.28f, new SimVec3(-1f, 0f, 0f));

            // 6. Central Airdrop Zone (between A & B)
            var airdrop = g.AddNode(NodeAirdropCenter, "中立空投区", NodeType.AirdropZone, new SimVec3(0f, 0f, 3f), 5.5f);
            AddRingSlots(airdrop, 6, 3.2f, 0.16f, new SimVec3(0f, 0f, 1f));

            // Pre-placed Commander Energy Barrier Slots (GDD §6.3, symmetric flanks per D-005)
            g.AddBarrierSlot(BarrierChokeA, "A口能量屏障槽", NodeChokeA, NodeCaptureA, new SimVec3(-17f, 0f, -1f), 0f, 8f, 3.6f);
            g.AddBarrierSlot(BarrierChokeB, "B口能量屏障槽", NodeChokeB, NodeCaptureB, new SimVec3(17f, 0f, -1f), 0f, 8f, 3.6f);
            g.AddBarrierSlot(BarrierMidPass, "中路能量屏障槽", NodeMidBuffer, NodeAirdropCenter, new SimVec3(0f, 0f, -5.5f), 0f, 7.5f, 3.6f);
            g.AddBarrierSlot(BarrierFlankWest, "西翼屏障槽", NodeFlankWest, NodeCaptureA, new SimVec3(-25f, 0f, 4f), 45f, 6.5f, 3.4f);
            g.AddBarrierSlot(BarrierFlankEast, "东翼屏障槽", NodeFlankEast, NodeCaptureB, new SimVec3(25f, 0f, 4f), -45f, 6.5f, 3.4f);

            // Edges: Attacker rear -> frontline
            g.AddEdge(NodeAttackerRepair, NodeChokeA);
            g.AddEdge(NodeAttackerRepair, NodeMidBuffer);
            g.AddEdge(NodeAttackerRepair, NodeChokeB);
            g.AddEdge(NodeAttackerRepair, NodeFlankWest, blocksLos: true);
            g.AddEdge(NodeAttackerRepair, NodeFlankEast, blocksLos: true);

            // Frontline horizontal links
            g.AddEdge(NodeChokeA, NodeMidBuffer);
            g.AddEdge(NodeMidBuffer, NodeChokeB);
            g.AddEdge(NodeChokeA, NodeFlankWest, blocksLos: true);
            g.AddEdge(NodeChokeB, NodeFlankEast, blocksLos: true);

            // Push lanes into A / B / Airdrop (with Barrier Slots)
            g.AddEdge(NodeChokeA, NodeCaptureA, barrierSlotId: BarrierChokeA);
            g.AddEdge(NodeChokeB, NodeCaptureB, barrierSlotId: BarrierChokeB);
            g.AddEdge(NodeMidBuffer, NodeAirdropCenter, barrierSlotId: BarrierMidPass);
            g.AddEdge(NodeAirdropCenter, NodeCaptureA);
            g.AddEdge(NodeAirdropCenter, NodeCaptureB);

            // Flank bypasses
            g.AddEdge(NodeFlankWest, NodeCaptureA, blocksLos: true, barrierSlotId: BarrierFlankWest);
            g.AddEdge(NodeFlankEast, NodeCaptureB, blocksLos: true, barrierSlotId: BarrierFlankEast);
            g.AddEdge(NodeFlankWest, NodeHighGroundA, requiresHighMobility: true, blocksLos: true);
            g.AddEdge(NodeFlankEast, NodeHighGroundB, requiresHighMobility: true, blocksLos: true);

            // High ground ramps (defender side walkable) & leap shortcuts (attacker side leap)
            g.AddEdge(NodeCaptureA, NodeHighGroundA, requiresHighMobility: true);
            g.AddEdge(NodeCaptureB, NodeHighGroundB, requiresHighMobility: true);
            g.AddEdge(NodeHighGroundA, NodeHighGroundB);
            g.AddEdge(NodeHighGroundA, NodeDefenderRepair);
            g.AddEdge(NodeHighGroundB, NodeDefenderRepair);

            // Defender rear -> points
            g.AddEdge(NodeDefenderRepair, NodeCaptureA);
            g.AddEdge(NodeDefenderRepair, NodeCaptureB);
            g.AddEdge(NodeDefenderRepair, NodeAirdropCenter);

            return g;
        }
    }
}
