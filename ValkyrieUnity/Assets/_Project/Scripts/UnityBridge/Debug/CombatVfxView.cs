using System.Collections.Generic;
using UnityEngine;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Match;
using Valkyrie.UnityBridge.Core;

namespace Valkyrie.UnityBridge.Debug
{
    /// <summary>
    /// Renders lightweight Stage 1 combat visuals and AR tactical lines:
    /// - Ranged Shot / Skill beams
    /// - Curved glowing 3D Melee Slash arcs (D-004)
    /// - Lateral Jet-Dodge thruster trails (D-004)
    /// - Green retreat guide line, ProtectCore tether lines & SyncBurst focus-fire lines (GDD §7.3)
    /// </summary>
    public sealed class CombatVfxView : MonoBehaviour
    {
        private sealed class BeamEffect
        {
            public LineRenderer Line;
            public float Remaining;
            public float Duration;
        }

        private readonly List<BeamEffect> _beams = new List<BeamEffect>(48);
        private readonly List<LineRenderer> _tacticalLinePool = new List<LineRenderer>(24);
        private LineRenderer _cardPreviewRing;
        private LineRenderer _ambushZoneRing;
        private Material _lineMat;

        private void Awake()
        {
            _lineMat = GreyboxMaterialUtil.CreateLineMaterial();
        }

        private BeamEffect RentLine(int pointCount)
        {
            if (_lineMat == null) _lineMat = GreyboxMaterialUtil.CreateLineMaterial();
            for (int i = 0; i < _beams.Count; i++)
            {
                if (_beams[i].Remaining <= 0f)
                {
                    _beams[i].Line.positionCount = pointCount;
                    return _beams[i];
                }
            }

            var go = new GameObject($"VfxLine_{_beams.Count}");
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = _lineMat;
            lr.positionCount = pointCount;
            var slot = new BeamEffect { Line = lr };
            _beams.Add(slot);
            return slot;
        }

        public void SpawnBeam(Vector3 from, Vector3 to, Color color, float width, float duration)
        {
            var slot = RentLine(2);
            slot.Line.gameObject.SetActive(true);
            slot.Line.SetPosition(0, from + Vector3.up * 1.25f);
            slot.Line.SetPosition(1, to + Vector3.up * 1.15f);
            slot.Line.startWidth = width;
            slot.Line.endWidth = width * 0.55f;
            slot.Line.startColor = color;
            slot.Line.endColor = new Color(color.r, color.g, color.b, 0.3f);
            slot.Duration = duration;
            slot.Remaining = duration;
        }

        /// <summary>
        /// Draws a distinct bright 7-point crescent slash arc in front of a melee attacker (D-004).
        /// </summary>
        public void SpawnMeleeSlash(Vector3 attackerPos, Vector3 targetPos, Color color)
        {
            var slot = RentLine(7);
            slot.Line.gameObject.SetActive(true);

            Vector3 dir = targetPos - attackerPos;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.001f) dir = Vector3.forward;
            dir.Normalize();

            Vector3 center = attackerPos + Vector3.up * 1.2f;
            float radius = Mathf.Clamp(Vector3.Distance(attackerPos, targetPos) * 0.78f, 1.5f, 3.6f);
            Vector3 right = Vector3.Cross(Vector3.up, dir).normalized;

            for (int i = 0; i < 7; i++)
            {
                float t = (i / 6f) * 2f - 1f; // -1 .. +1
                float angle = t * 65f * Mathf.Deg2Rad;
                Vector3 offset = (dir * Mathf.Cos(angle) + right * Mathf.Sin(angle)) * radius;
                offset.y = t * 0.35f; // Diagonal slash tilt
                slot.Line.SetPosition(i, center + offset);
            }

            slot.Line.startWidth = 0.38f;
            slot.Line.endWidth = 0.14f;
            slot.Line.startColor = color;
            slot.Line.endColor = new Color(1f, 0.96f, 0.65f, 0.95f);
            slot.Duration = 0.24f;
            slot.Remaining = 0.24f;
        }

        /// <summary>
        /// Draws a crisp jet-thruster streak showing an active lateral dodge sidestep (D-004).
        /// </summary>
        public void SpawnDodgeTrail(Vector3 from, Vector3 to, Color color)
        {
            var slot = RentLine(2);
            slot.Line.gameObject.SetActive(true);
            slot.Line.SetPosition(0, from + Vector3.up * 0.9f);
            slot.Line.SetPosition(1, to + Vector3.up * 0.9f);
            slot.Line.startWidth = 0.26f;
            slot.Line.endWidth = 0.08f;
            slot.Line.startColor = new Color(color.r, color.g, color.b, 0.25f);
            slot.Line.endColor = new Color(0.88f, 0.98f, 1.0f, 0.95f);
            slot.Duration = 0.42f;
            slot.Remaining = 0.42f;
        }

        public void SpawnRingBurst(Vector3 center, float radius, Color color, float duration = 0.55f)
        {
            const int segments = 24;
            var slot = RentLine(segments + 1);
            slot.Line.gameObject.SetActive(true);
            for (int i = 0; i <= segments; i++)
            {
                float ang = (i / (float)segments) * Mathf.PI * 2f;
                slot.Line.SetPosition(i, center + new Vector3(Mathf.Cos(ang) * radius, 0.35f, Mathf.Sin(ang) * radius));
            }
            slot.Line.startWidth = 0.42f;
            slot.Line.endWidth = 0.42f;
            slot.Line.startColor = color;
            slot.Line.endColor = color;
            slot.Duration = duration;
            slot.Remaining = duration;
        }

        public void RenderCardPreview(bool active, Vector3 center, float radius, Color color)
        {
            if (_cardPreviewRing == null)
            {
                _cardPreviewRing = CreateLoopLine("CardAimPreviewRing", 28);
            }
            if (_cardPreviewRing.gameObject.activeSelf != active)
            {
                _cardPreviewRing.gameObject.SetActive(active);
            }
            if (!active) return;

            UpdateCircleLine(_cardPreviewRing, center + Vector3.up * 0.25f, Mathf.Max(1.2f, radius), color, 0.32f, 28);
        }

        private LineRenderer CreateLoopLine(string name, int segments)
        {
            if (_lineMat == null) _lineMat = GreyboxMaterialUtil.CreateLineMaterial();
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = _lineMat;
            lr.positionCount = segments + 1;
            go.SetActive(false);
            return lr;
        }

        private static void UpdateCircleLine(LineRenderer lr, Vector3 center, float radius, Color color, float width, int segments)
        {
            for (int i = 0; i <= segments; i++)
            {
                float ang = (i / (float)segments) * Mathf.PI * 2f;
                lr.SetPosition(i, center + new Vector3(Mathf.Cos(ang) * radius, 0f, Mathf.Sin(ang) * radius));
            }
            lr.startWidth = width;
            lr.endWidth = width;
            lr.startColor = color;
            lr.endColor = color;
        }

        public void TickAndRenderTacticalLines(SimWorld world, TeamSide playerTeam, float dt)
        {
            for (int i = 0; i < _beams.Count; i++)
            {
                var b = _beams[i];
                if (b.Remaining <= 0f) continue;
                b.Remaining -= dt;
                if (b.Remaining <= 0f)
                {
                    b.Line.gameObject.SetActive(false);
                }
            }

            int used = 0;
            var cmd = world.GetCommands(playerTeam);
            var repairNode = world.Graph.FindNodeByType(NodeType.RepairStation, playerTeam);
            var coreUnit = cmd.CoreAnchorUnitId >= 0 ? world.GetUnit(cmd.CoreAnchorUnitId) : null;
            var syncTarget = cmd.SynergyWindowTimer > 0f && cmd.SynergyTargetUnitId >= 0
                ? world.GetUnit(cmd.SynergyTargetUnitId)
                : null;

            for (int i = 0; i < world.Units.Count; i++)
            {
                var u = world.Units[i];
                if (!u.IsAlive || u.Team != playerTeam) continue;

                // 1. Green retreat guide line to Repair Station
                if ((u.WasRetreatingToRepair || u.IsRetreating || cmd.Tempo == TempoLevel.EmergencyRetreat)
                    && repairNode != null && !u.HoldRearguardOverride)
                {
                    DrawTacticalLine(ref used, u.Position.ToUnity() + Vector3.up * 0.2f,
                        repairNode.Position.ToUnity() + Vector3.up * 0.2f,
                        new Color(0.18f, 0.92f, 0.45f, 0.85f), 0.18f);
                }

                // 2. ProtectCore tether lines
                if (cmd.Synergy == SynergyPolicy.ProtectCore && coreUnit != null && coreUnit.IsAlive && coreUnit.UnitId != u.UnitId && !u.IsOperatingIndependently)
                {
                    DrawTacticalLine(ref used, u.Position.ToUnity() + Vector3.up * 0.25f,
                        coreUnit.Position.ToUnity() + Vector3.up * 0.25f,
                        new Color(0.28f, 0.76f, 1.0f, 0.55f), 0.12f);
                }

                // 3. SyncBurst / AmbushPocket / Playbook focus-fire lock lines
                if (syncTarget != null && syncTarget.IsAlive && !u.IsOperatingIndependently)
                {
                    Color lockCol = cmd.Synergy == SynergyPolicy.SyncBurst
                        ? new Color(1.0f, 0.24f, 0.20f, 0.85f)
                        : new Color(1.0f, 0.68f, 0.14f, 0.85f);
                    DrawTacticalLine(ref used, u.Position.ToUnity() + Vector3.up * 0.4f,
                        syncTarget.Position.ToUnity() + Vector3.up * 0.9f,
                        lockCol, 0.16f);
                }

                // 4. Man-marking tether line (D-006)
                int markedId = cmd.GetMarkingTarget(u.SquadIndex);
                if (markedId >= 0)
                {
                    var marked = world.GetUnit(markedId);
                    if (marked != null && marked.IsAlive && SimVec3.FlatDistance(u.Position, marked.Position) <= 36f)
                    {
                        DrawTacticalLine(ref used, u.Position.ToUnity() + Vector3.up * 0.3f,
                            marked.Position.ToUnity() + Vector3.up * 0.3f,
                            new Color(0.95f, 0.36f, 0.92f, 0.48f), 0.10f);
                    }
                }
            }

            // 5. Ambush Kill Zone floor ring during LureAndAmbush Setup/Pull/Spring (D-006)
            if (_ambushZoneRing == null)
            {
                _ambushZoneRing = CreateLoopLine("AmbushKillZoneRing", 28);
            }
            bool showAmbush = cmd.MainTactic == Valkyrie.Simulation.Units.MainTactic.LureAndAmbush
                && (cmd.ActivePlaybookPhase == 1 || cmd.ActivePlaybookPhase == 2 || cmd.ActivePlaybookPhase == 3)
                && cmd.PlaybookKillZoneNodeId >= 0;
            if (_ambushZoneRing.gameObject.activeSelf != showAmbush)
            {
                _ambushZoneRing.gameObject.SetActive(showAmbush);
            }
            if (showAmbush)
            {
                var killNode = world.Graph.GetNode(cmd.PlaybookKillZoneNodeId);
                if (killNode != null)
                {
                    bool isSpring = cmd.ActivePlaybookPhase == 3;
                    Color zoneCol = isSpring
                        ? new Color(1.0f, 0.22f, 0.16f, 0.85f)
                        : new Color(1.0f, 0.72f, 0.16f, 0.48f);
                    UpdateCircleLine(_ambushZoneRing, killNode.Position.ToUnity() + Vector3.up * 0.16f,
                        isSpring ? 12.5f : 11.0f, zoneCol, isSpring ? 0.36f : 0.20f, 28);
                }
            }

            for (int i = used; i < _tacticalLinePool.Count; i++)
            {
                _tacticalLinePool[i].gameObject.SetActive(false);
            }
        }

        private void DrawTacticalLine(ref int used, Vector3 a, Vector3 b, Color color, float width)
        {
            if (_lineMat == null) _lineMat = GreyboxMaterialUtil.CreateLineMaterial();
            while (_tacticalLinePool.Count <= used)
            {
                var go = new GameObject($"TacticalLine_{_tacticalLinePool.Count}");
                go.transform.SetParent(transform, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = _lineMat;
                lr.positionCount = 2;
                _tacticalLinePool.Add(lr);
            }

            var line = _tacticalLinePool[used++];
            line.gameObject.SetActive(true);
            line.SetPosition(0, a);
            line.SetPosition(1, b);
            line.startWidth = width;
            line.endWidth = width;
            line.startColor = color;
            line.endColor = color;
        }
    }
}
