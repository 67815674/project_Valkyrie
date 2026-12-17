using System;
using System.Collections.Generic;
using Valkyrie.Simulation.Core;

namespace Valkyrie.Simulation.Map
{
    public enum NodeType
    {
        CaptureA = 0,
        CaptureB = 1,
        Choke = 2,
        HighGround = 3,
        Flank = 4,
        RepairStation = 5,
        AirdropZone = 6
    }

    public sealed class CoverSlot
    {
        public int SlotId;
        public int NodeId;
        public SimVec3 Position;
        public SimVec3 CoverFacing;
        public float CoverReduction; // 0..0.5 damage reduction when attacked from CoverFacing hemisphere
        public int OccupantUnitId = -1;

        public bool IsOccupied => OccupantUnitId >= 0;
    }

    public sealed class BarrierSlot
    {
        public int BarrierId;
        public string Name;
        public int NodeA;
        public int NodeB;
        public SimVec3 Center;
        public float RotationYDeg;
        public float Width;
        public float Height;

        public bool IsActive;
        public TeamSide OwnerTeam;
        public int OwnerUnitId = -1;
        public float CurrentHp;
        public float MaxHp;
        public float RemainingDuration;

        public void Activate(TeamSide team, int ownerUnitId, float hp, float duration)
        {
            IsActive = true;
            OwnerTeam = team;
            OwnerUnitId = ownerUnitId;
            MaxHp = hp;
            CurrentHp = hp;
            RemainingDuration = duration;
        }

        public void Deactivate()
        {
            IsActive = false;
            OwnerTeam = TeamSide.Neutral;
            OwnerUnitId = -1;
            CurrentHp = 0f;
            RemainingDuration = 0f;
        }
    }

    public sealed class TacticalEdge
    {
        public int NodeA;
        public int NodeB;
        public float Distance;
        public bool RequiresHighMobility;
        public bool BlocksLineOfSight;
        public int BarrierSlotId = -1;

        public bool Connects(int a, int b)
        {
            return (NodeA == a && NodeB == b) || (NodeA == b && NodeB == a);
        }

        public int Other(int nodeId) => nodeId == NodeA ? NodeB : NodeA;
    }

    public sealed class TacticalNode
    {
        public int NodeId;
        public string Name;
        public NodeType Type;
        public TeamSide HomeTeam;
        public SimVec3 Position;
        public float Elevation;
        public float Radius;
        public float SmokeTimer;
        public bool IsSmoked => SmokeTimer > 0f;
        public readonly List<CoverSlot> Slots = new List<CoverSlot>();
    }

    public sealed class TacticalGraph
    {
        public readonly List<TacticalNode> Nodes = new List<TacticalNode>();
        public readonly List<TacticalEdge> Edges = new List<TacticalEdge>();
        public readonly List<BarrierSlot> Barriers = new List<BarrierSlot>();

        private readonly Dictionary<int, TacticalNode> _nodeById = new Dictionary<int, TacticalNode>();
        private readonly Dictionary<int, CoverSlot> _slotById = new Dictionary<int, CoverSlot>();
        private readonly Dictionary<int, BarrierSlot> _barrierById = new Dictionary<int, BarrierSlot>();

        public TacticalNode AddNode(int id, string name, NodeType type, SimVec3 pos, float radius, TeamSide homeTeam = TeamSide.Neutral)
        {
            var node = new TacticalNode
            {
                NodeId = id,
                Name = name,
                Type = type,
                HomeTeam = homeTeam,
                Position = pos,
                Elevation = pos.Y,
                Radius = radius
            };
            Nodes.Add(node);
            _nodeById[id] = node;
            return node;
        }

        public CoverSlot AddCoverSlot(int slotId, int nodeId, SimVec3 pos, SimVec3 facing, float coverReduction)
        {
            var slot = new CoverSlot
            {
                SlotId = slotId,
                NodeId = nodeId,
                Position = pos,
                CoverFacing = facing.FlatNormalized,
                CoverReduction = SimMath.Clamp(coverReduction, 0f, 0.55f)
            };
            _nodeById[nodeId].Slots.Add(slot);
            _slotById[slotId] = slot;
            return slot;
        }

        public BarrierSlot AddBarrierSlot(int barrierId, string name, int nodeA, int nodeB, SimVec3 center, float rotY, float width = 7f, float height = 3.5f)
        {
            var barrier = new BarrierSlot
            {
                BarrierId = barrierId,
                Name = name,
                NodeA = nodeA,
                NodeB = nodeB,
                Center = center,
                RotationYDeg = rotY,
                Width = width,
                Height = height
            };
            Barriers.Add(barrier);
            _barrierById[barrierId] = barrier;
            return barrier;
        }

        public TacticalEdge AddEdge(int nodeA, int nodeB, bool requiresHighMobility = false, bool blocksLos = false, int barrierSlotId = -1)
        {
            var a = _nodeById[nodeA];
            var b = _nodeById[nodeB];
            var edge = new TacticalEdge
            {
                NodeA = nodeA,
                NodeB = nodeB,
                Distance = SimVec3.Distance(a.Position, b.Position),
                RequiresHighMobility = requiresHighMobility,
                BlocksLineOfSight = blocksLos,
                BarrierSlotId = barrierSlotId
            };
            Edges.Add(edge);
            return edge;
        }

        public TacticalNode GetNode(int nodeId) => _nodeById.TryGetValue(nodeId, out var n) ? n : null;
        public CoverSlot GetSlot(int slotId) => _slotById.TryGetValue(slotId, out var s) ? s : null;
        public BarrierSlot GetBarrier(int barrierId) => _barrierById.TryGetValue(barrierId, out var b) ? b : null;

        public TacticalNode FindNodeByType(NodeType type, TeamSide homeTeam = TeamSide.Neutral)
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (n.Type == type && (homeTeam == TeamSide.Neutral || n.HomeTeam == homeTeam))
                {
                    return n;
                }
            }
            return null;
        }

        public bool IsEdgeBlockedByBarrier(TacticalEdge edge)
        {
            if (edge.BarrierSlotId < 0) return false;
            var barrier = GetBarrier(edge.BarrierSlotId);
            return barrier != null && barrier.IsActive;
        }

        /// <summary>
        /// Checks direct line of sight between two tactical nodes, accounting for active Commander energy barriers
        /// and sight-blocking flank walls.
        /// </summary>
        public bool HasLineOfSight(int fromNodeId, int toNodeId)
        {
            if (fromNodeId == toNodeId) return true;

            var a = GetNode(fromNodeId);
            var b = GetNode(toNodeId);
            if (a == null || b == null) return false;

            // Smoke Screen blocks ranged LOS entering or leaving a smoked node (close same-node combat unaffected)
            if (a.IsSmoked || b.IsSmoked) return false;

            // Direct edge check first
            for (int i = 0; i < Edges.Count; i++)
            {
                var e = Edges[i];
                if (e.Connects(fromNodeId, toNodeId))
                {
                    if (e.BlocksLineOfSight) return false;
                    if (IsEdgeBlockedByBarrier(e)) return false;
                    return true;
                }
            }

            // Flank corridors are visually isolated from non-adjacent mainline nodes
            if (a.Type == NodeType.Flank || b.Type == NodeType.Flank) return false;
            // Repair stations are shielded behind spawn cover
            if (a.Type == NodeType.RepairStation || b.Type == NodeType.RepairStation) return false;

            float maxElev = Math.Max(a.Elevation, b.Elevation);

            // Check if any intermediate smoked node blocks the sight segment
            for (int i = 0; i < Nodes.Count; i++)
            {
                var n = Nodes[i];
                if (!n.IsSmoked || n.NodeId == fromNodeId || n.NodeId == toNodeId) continue;
                if (SegmentPassesNearPointXZ(a.Position, b.Position, n.Position, n.Radius * 0.85f)
                    && maxElev < n.Elevation + 4.5f)
                {
                    return false;
                }
            }

            // Check if any active barrier intersects the 2D sight segment
            for (int i = 0; i < Barriers.Count; i++)
            {
                var bar = Barriers[i];
                if (!bar.IsActive) continue;
                if (SegmentPassesNearPointXZ(a.Position, b.Position, bar.Center, bar.Width * 0.55f))
                {
                    // High ground (e.g. 4.0m) can shoot over ground-level barriers (3.6m)
                    if (maxElev < bar.Center.Y + bar.Height)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool SegmentPassesNearPointXZ(SimVec3 a, SimVec3 b, SimVec3 p, float radius)
        {
            float vx = b.X - a.X;
            float vz = b.Z - a.Z;
            float wx = p.X - a.X;
            float wz = p.Z - a.Z;
            float segLenSq = vx * vx + vz * vz;
            if (segLenSq < 1e-4f) return false;
            float t = SimMath.Clamp01((wx * vx + wz * vz) / segLenSq);
            float cx = a.X + vx * t;
            float cz = a.Z + vz * t;
            float dx = p.X - cx;
            float dz = p.Z - cz;
            return (dx * dx + dz * dz) <= radius * radius;
        }

        public BarrierSlot FindBlockingBarrierOnPath(int fromNodeId, int toNodeId, TeamSide unitTeam)
        {
            for (int i = 0; i < Edges.Count; i++)
            {
                var e = Edges[i];
                if (!e.Connects(fromNodeId, toNodeId)) continue;
                if (e.BarrierSlotId < 0) continue;
                var b = GetBarrier(e.BarrierSlotId);
                if (b != null && b.IsActive && b.OwnerTeam != unitTeam)
                {
                    return b;
                }
            }
            return null;
        }

        public bool HasDirectUnblockedPath(int fromNodeId, int toNodeId, bool canLeapHighGround)
        {
            if (fromNodeId == toNodeId) return true;
            for (int i = 0; i < Edges.Count; i++)
            {
                var e = Edges[i];
                if (!e.Connects(fromNodeId, toNodeId)) continue;
                if (e.RequiresHighMobility && !canLeapHighGround) continue;
                if (IsEdgeBlockedByBarrier(e)) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Dijkstra shortest path returning the immediate next node step and total distance.
        /// Active barriers block passage. Optional extraNodeCost enables threat-aware routing
        /// so retreating or flanking units avoid walking straight through enemy-held chokes (D-004).
        /// </summary>
        public bool TryGetNextStep(
            int startNodeId,
            int goalNodeId,
            bool canLeapHighGround,
            out int nextNodeId,
            out bool requiresLeap,
            out float totalDistance,
            Func<int, float> extraNodeCost = null)
        {
            nextNodeId = startNodeId;
            requiresLeap = false;
            totalDistance = 0f;
            if (startNodeId == goalNodeId) return true;

            var dist = new Dictionary<int, float>(Nodes.Count);
            var prev = new Dictionary<int, int>(Nodes.Count);
            var visited = new HashSet<int>();

            for (int i = 0; i < Nodes.Count; i++)
            {
                dist[Nodes[i].NodeId] = float.PositiveInfinity;
            }
            dist[startNodeId] = 0f;

            while (visited.Count < Nodes.Count)
            {
                int current = -1;
                float best = float.PositiveInfinity;
                for (int i = 0; i < Nodes.Count; i++)
                {
                    int id = Nodes[i].NodeId;
                    if (visited.Contains(id)) continue;
                    float d = dist[id];
                    if (d < best)
                    {
                        best = d;
                        current = id;
                    }
                }

                if (current < 0 || float.IsPositiveInfinity(best)) break;
                if (current == goalNodeId) break;
                visited.Add(current);

                for (int i = 0; i < Edges.Count; i++)
                {
                    var e = Edges[i];
                    if (e.NodeA != current && e.NodeB != current) continue;
                    if (e.RequiresHighMobility && !canLeapHighGround) continue;
                    if (IsEdgeBlockedByBarrier(e)) continue;

                    int neighbor = e.Other(current);
                    if (visited.Contains(neighbor)) continue;
                    float penalty = (extraNodeCost != null && neighbor != goalNodeId) ? extraNodeCost(neighbor) : 0f;
                    float alt = best + e.Distance + penalty;
                    if (alt < dist[neighbor])
                    {
                        dist[neighbor] = alt;
                        prev[neighbor] = current;
                    }
                }
            }

            if (!prev.ContainsKey(goalNodeId)) return false;

            int step = goalNodeId;
            while (prev.TryGetValue(step, out int p) && p != startNodeId)
            {
                step = p;
            }

            nextNodeId = step;
            totalDistance = dist[goalNodeId];
            for (int i = 0; i < Edges.Count; i++)
            {
                if (Edges[i].Connects(startNodeId, nextNodeId))
                {
                    requiresLeap = Edges[i].RequiresHighMobility;
                    break;
                }
            }
            return true;
        }

        public CoverSlot ReserveSlot(int nodeId, int unitId, SimVec3 preferredThreatDir, int excludeSlotId = -1, int formationRow = 1)
        {
            var node = GetNode(nodeId);
            if (node == null || node.Slots.Count == 0) return null;

            SimVec3 threatFlat = preferredThreatDir.FlatNormalized;
            CoverSlot best = null;
            float bestScore = float.NegativeInfinity;
            for (int i = 0; i < node.Slots.Count; i++)
            {
                var slot = node.Slots[i];
                if (slot.OccupantUnitId >= 0 && slot.OccupantUnitId != unitId) continue;
                if (slot.SlotId == excludeSlotId && node.Slots.Count > 1) continue;

                float alignment = SimVec3.Dot(slot.CoverFacing, threatFlat);
                float score = slot.CoverReduction * 2.4f + alignment;
                if (slot.OccupantUnitId == unitId) score += 0.25f;

                // Formation row depth bias: 0 = Front (closer to threat), 2 = Back (further from threat)
                if (formationRow == 0 || formationRow == 2)
                {
                    float depth = SimVec3.Dot((slot.Position - node.Position).FlatNormalized, threatFlat);
                    score += formationRow == 0 ? depth * 1.35f : -depth * 1.35f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = slot;
                }
            }

            if (best != null)
            {
                best.OccupantUnitId = unitId;
            }
            return best;
        }

        public BarrierSlot FindNearestAvailableBarrier(SimVec3 pos, float maxDistance = float.PositiveInfinity)
        {
            BarrierSlot best = null;
            float bestDist = maxDistance;
            for (int i = 0; i < Barriers.Count; i++)
            {
                var b = Barriers[i];
                if (b.IsActive) continue;
                float d = SimVec3.FlatDistance(pos, b.Center);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = b;
                }
            }
            return best;
        }

        public TacticalNode FindClosestNode(SimVec3 pos)
        {
            TacticalNode best = null;
            float bestDist = float.PositiveInfinity;
            for (int i = 0; i < Nodes.Count; i++)
            {
                float d = SimVec3.FlatDistance(pos, Nodes[i].Position);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = Nodes[i];
                }
            }
            return best;
        }

        public void ReleaseUnitSlots(int unitId)
        {
            foreach (var kv in _slotById)
            {
                if (kv.Value.OccupantUnitId == unitId)
                {
                    kv.Value.OccupantUnitId = -1;
                }
            }
        }
    }
}
