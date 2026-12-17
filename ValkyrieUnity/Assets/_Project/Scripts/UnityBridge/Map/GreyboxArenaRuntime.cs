using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using Valkyrie.Simulation.Combat;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Map;
using Valkyrie.Simulation.Match;
using Valkyrie.UnityBridge.Core;

namespace Valkyrie.UnityBridge.Map
{
    public enum ArenaClickTargetKind
    {
        FocusA = 0,
        FocusB = 1,
        AirdropZone = 2
    }

    public sealed class ArenaClickableZone : MonoBehaviour
    {
        public ArenaClickTargetKind Kind;
    }

    /// <summary>
    /// Procedurally constructs the Stage 1 low-saturation 3D greybox arena strictly aligned to TacticalGraph,
    /// bakes runtime NavMeshData, renders tactical overlays (Tab view), capture rings, airdrop pillar, and barrier slots.
    /// </summary>
    public sealed class GreyboxArenaRuntime : MonoBehaviour
    {
        private sealed class BarrierVisual
        {
            public int BarrierId;
            public GameObject Root;
            public Renderer WallRenderer;
            public Renderer EmitterRenderer;
            public NavMeshObstacle Obstacle;
        }

        private readonly Dictionary<int, BarrierVisual> _barriers = new Dictionary<int, BarrierVisual>();
        private readonly Dictionary<int, GameObject> _smokeClouds = new Dictionary<int, GameObject>();
        private readonly List<GameObject> _tacticalOverlayObjects = new List<GameObject>();
        private readonly List<Renderer> _semiTransparentRoofs = new List<Renderer>();

        private Renderer _pointARingRenderer;
        private Renderer _pointBRingRenderer;
        private GameObject _airdropBeaconRoot;
        private GameObject _airdropCrate;
        private Renderer _airdropBeaconRenderer;

        private NavMeshData _navMeshData;
        private NavMeshDataInstance _navMeshInstance;
        private bool _tacticalLayerVisible;

        private Material _matFloor;
        private Material _matHighGround;
        private Material _matCover;
        private Material _matWall;
        private Material _matLine;

        public void BuildFromGraph(TacticalGraph graph)
        {
            ClearExisting();

            // Low-saturation clean sci-fi greybox palette (GDD §7.3 visual de-noising)
            _matFloor = GreyboxMaterialUtil.CreateLit(new Color(0.84f, 0.87f, 0.90f), 0.15f);
            _matHighGround = GreyboxMaterialUtil.CreateLit(new Color(0.73f, 0.78f, 0.83f), 0.2f);
            _matCover = GreyboxMaterialUtil.CreateLit(new Color(0.56f, 0.62f, 0.68f), 0.25f);
            _matWall = GreyboxMaterialUtil.CreateLit(new Color(0.65f, 0.70f, 0.75f), 0.15f);
            _matLine = GreyboxMaterialUtil.CreateLineMaterial();

            var geoRoot = new GameObject("ArenaGeometry").transform;
            geoRoot.SetParent(transform, false);

            // 1. Main arena ground slab
            CreateBox("GroundFloor", geoRoot, new Vector3(0f, -0.5f, 0f), new Vector3(84f, 1f, 88f), _matFloor);

            // Outer low boundary walls
            CreateBox("Wall_West", geoRoot, new Vector3(-41.5f, 1.5f, 0f), new Vector3(1.5f, 3f, 88f), _matWall);
            CreateBox("Wall_East", geoRoot, new Vector3(41.5f, 1.5f, 0f), new Vector3(1.5f, 3f, 88f), _matWall);
            CreateBox("Wall_South", geoRoot, new Vector3(0f, 1.5f, -43.5f), new Vector3(84f, 3f, 1.5f), _matWall);
            CreateBox("Wall_North", geoRoot, new Vector3(0f, 1.5f, 43.5f), new Vector3(84f, 3f, 1.5f), _matWall);

            // Choke sightline divider walls (separate flank corridors & mid lanes visually)
            var wallLeft = CreateBox("Divider_WestChoke", geoRoot, new Vector3(-25f, 2.2f, -11f), new Vector3(3.5f, 4.4f, 10f), _matWall);
            var wallRight = CreateBox("Divider_EastChoke", geoRoot, new Vector3(25f, 2.2f, -11f), new Vector3(3.5f, 4.4f, 10f), _matWall);
            var wallMidL = CreateBox("Divider_MidLeft", geoRoot, new Vector3(-8.5f, 2.0f, -6f), new Vector3(3.2f, 4.0f, 9f), _matWall);
            var wallMidR = CreateBox("Divider_MidRight", geoRoot, new Vector3(8.5f, 2.0f, -6f), new Vector3(3.2f, 4.0f, 9f), _matWall);
            _semiTransparentRoofs.Add(wallLeft.GetComponent<Renderer>());
            _semiTransparentRoofs.Add(wallRight.GetComponent<Renderer>());
            _semiTransparentRoofs.Add(wallMidL.GetComponent<Renderer>());
            _semiTransparentRoofs.Add(wallMidR.GetComponent<Renderer>());

            // 2. Elevated High Ground decks + bridge + Defender ramps
            CreateBox("HighGround_WestDeck", geoRoot, new Vector3(-10f, 2f, 18f), new Vector3(10f, 4f, 9f), _matHighGround);
            CreateBox("HighGround_EastDeck", geoRoot, new Vector3(10f, 2f, 18f), new Vector3(10f, 4f, 9f), _matHighGround);
            CreateBox("HighGround_Bridge", geoRoot, new Vector3(0f, 3.6f, 18f), new Vector3(10f, 0.8f, 4.5f), _matHighGround);

            // Walkable sloped ramps connecting Defender side to High Grounds
            CreateRamp("Ramp_WestHighGround", geoRoot, new Vector3(-10f, 2f, 26f), new Vector3(4.5f, 0.5f, 9.5f), 25f, _matHighGround);
            CreateRamp("Ramp_EastHighGround", geoRoot, new Vector3(10f, 2f, 26f), new Vector3(4.5f, 0.5f, 9.5f), 25f, _matHighGround);

            // 3. Tactical Nodes, Cover Slots, Clickable Zones & AR Rings
            var nodesRoot = new GameObject("TacticalNodes").transform;
            nodesRoot.SetParent(transform, false);

            for (int i = 0; i < graph.Nodes.Count; i++)
            {
                var node = graph.Nodes[i];
                BuildNodeVisuals(node, nodesRoot);
            }

            // 4. Commander Barrier Slots (with NavMeshObstacle)
            var barriersRoot = new GameObject("BarrierSlots").transform;
            barriersRoot.SetParent(transform, false);
            for (int i = 0; i < graph.Barriers.Count; i++)
            {
                BuildBarrierSlotVisual(graph.Barriers[i], barriersRoot);
            }

            // 5. Holographic Tactical Layer (Tab overlay: node links & sightlines)
            BuildTacticalOverlay(graph);
            SetTacticalLayerVisible(false);

            // 6. Bake runtime NavMesh over greybox walkable geometry
            BakeRuntimeNavMesh(geoRoot);
        }

        private void BuildNodeVisuals(TacticalNode node, Transform parent)
        {
            Vector3 pos = node.Position.ToUnity();
            var nodeGo = new GameObject($"Node_{node.NodeId}_{node.Type}");
            nodeGo.transform.SetParent(parent, false);
            nodeGo.transform.position = pos;

            // Translucent Smoke Screen sphere (hidden unless Smoke Screen card is active on this node)
            var smoke = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            smoke.name = $"SmokeCloud_{node.NodeId}";
            smoke.transform.SetParent(nodeGo.transform, false);
            smoke.transform.localPosition = new Vector3(0f, 1.8f, 0f);
            smoke.transform.localScale = new Vector3(node.Radius * 1.9f, 5.2f, node.Radius * 1.9f);
            Destroy(smoke.GetComponent<Collider>());
            smoke.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.76f, 0.82f, 0.86f, 0.56f));
            smoke.SetActive(false);
            _smokeClouds[node.NodeId] = smoke;

            // Low cover blocks at each CoverSlot facing direction
            for (int s = 0; s < node.Slots.Count; s++)
            {
                var slot = node.Slots[s];
                if (slot.CoverReduction >= 0.20f)
                {
                    Vector3 slotPos = slot.Position.ToUnity();
                    Vector3 facing = slot.CoverFacing.ToUnity().normalized;
                    Vector3 coverPos = slotPos + facing * 1.15f + Vector3.up * 0.55f;
                    var cover = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    cover.name = $"Cover_{slot.SlotId}";
                    cover.transform.SetParent(nodeGo.transform, false);
                    cover.transform.position = coverPos;
                    cover.transform.rotation = Quaternion.LookRotation(facing, Vector3.up);
                    cover.transform.localScale = new Vector3(1.5f, 1.1f, 0.45f);
                    cover.GetComponent<Renderer>().sharedMaterial = _matCover;
                }
            }

            // Special node floor AR discs & clickable triggers
            switch (node.Type)
            {
                case NodeType.CaptureA:
                case NodeType.CaptureB:
                {
                    var disc = CreateFlatDisc(node.Type == NodeType.CaptureA ? "Ring_PointA" : "Ring_PointB",
                        nodeGo.transform, pos + Vector3.up * 0.06f, node.Radius * 2f,
                        GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.95f, 0.30f, 0.25f, 0.35f)));
                    var clickable = disc.AddComponent<ArenaClickableZone>();
                    clickable.Kind = node.Type == NodeType.CaptureA ? ArenaClickTargetKind.FocusA : ArenaClickTargetKind.FocusB;

                    if (node.Type == NodeType.CaptureA) _pointARingRenderer = disc.GetComponent<Renderer>();
                    else _pointBRingRenderer = disc.GetComponent<Renderer>();
                    break;
                }

                case NodeType.RepairStation:
                {
                    Color repairCol = node.HomeTeam == TeamSide.Attacker
                        ? new Color(0.20f, 0.85f, 0.48f, 0.35f)
                        : new Color(0.95f, 0.52f, 0.24f, 0.30f);
                    CreateFlatDisc($"RepairPad_{node.HomeTeam}", nodeGo.transform, pos + Vector3.up * 0.05f, node.Radius * 1.8f,
                        GreyboxMaterialUtil.CreateTransparentUnlit(repairCol));
                    break;
                }

                case NodeType.AirdropZone:
                {
                    var disc = CreateFlatDisc("AirdropPad", nodeGo.transform, pos + Vector3.up * 0.06f, node.Radius * 1.7f,
                        GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.98f, 0.84f, 0.16f, 0.25f)));
                    var clickable = disc.AddComponent<ArenaClickableZone>();
                    clickable.Kind = ArenaClickTargetKind.AirdropZone;

                    _airdropBeaconRoot = new GameObject("AirdropBeacon");
                    _airdropBeaconRoot.transform.SetParent(nodeGo.transform, false);
                    _airdropBeaconRoot.transform.position = pos;

                    // Sky-piercing warning pillar (GDD §7.3)
                    var pillar = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                    pillar.name = "WarningPillar";
                    pillar.transform.SetParent(_airdropBeaconRoot.transform, false);
                    pillar.transform.localPosition = new Vector3(0f, 14f, 0f);
                    pillar.transform.localScale = new Vector3(1.4f, 14f, 1.4f);
                    Destroy(pillar.GetComponent<Collider>());
                    _airdropBeaconRenderer = pillar.GetComponent<Renderer>();
                    _airdropBeaconRenderer.sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(1.0f, 0.86f, 0.12f, 0.35f));

                    // Physical airdrop supply crate
                    _airdropCrate = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    _airdropCrate.name = "AirdropCrate";
                    _airdropCrate.transform.SetParent(_airdropBeaconRoot.transform, false);
                    _airdropCrate.transform.localPosition = new Vector3(0f, 0.9f, 0f);
                    _airdropCrate.transform.localScale = new Vector3(1.8f, 1.8f, 1.8f);
                    Destroy(_airdropCrate.GetComponent<Collider>());
                    _airdropCrate.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateLit(new Color(1f, 0.82f, 0.10f), 0.5f);

                    _airdropBeaconRoot.SetActive(false);
                    break;
                }
            }
        }

        private void BuildBarrierSlotVisual(BarrierSlot slot, Transform parent)
        {
            var root = new GameObject($"BarrierSlot_{slot.BarrierId}");
            root.transform.SetParent(parent, false);
            root.transform.position = slot.Center.ToUnity();
            root.transform.rotation = Quaternion.Euler(0f, slot.RotationYDeg, 0f);

            // Subtle ground emitter strip always visible so players see where Commander walls can spawn
            var emitter = GameObject.CreatePrimitive(PrimitiveType.Cube);
            emitter.name = "EmitterBase";
            emitter.transform.SetParent(root.transform, false);
            emitter.transform.localPosition = new Vector3(0f, 0.08f, 0f);
            emitter.transform.localScale = new Vector3(slot.Width, 0.16f, 0.6f);
            Destroy(emitter.GetComponent<Collider>());
            var emitterRenderer = emitter.GetComponent<Renderer>();
            emitterRenderer.sharedMaterial = GreyboxMaterialUtil.CreateLit(new Color(0.42f, 0.48f, 0.55f));

            // Semi-transparent energy barrier wall + NavMeshObstacle carving (GDD §6.3)
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.name = "EnergyWall";
            wall.transform.SetParent(root.transform, false);
            wall.transform.localPosition = new Vector3(0f, slot.Height * 0.5f, 0f);
            wall.transform.localScale = new Vector3(slot.Width, slot.Height, 0.45f);
            Destroy(wall.GetComponent<Collider>());
            var wallRenderer = wall.GetComponent<Renderer>();
            wallRenderer.sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.55f, 0.25f, 0.98f, 0.48f));

            var obstacle = wall.AddComponent<NavMeshObstacle>();
            obstacle.carving = true;
            obstacle.size = Vector3.one;

            wall.SetActive(false);

            _barriers[slot.BarrierId] = new BarrierVisual
            {
                BarrierId = slot.BarrierId,
                Root = wall,
                WallRenderer = wallRenderer,
                EmitterRenderer = emitterRenderer,
                Obstacle = obstacle
            };
        }

        private void BuildTacticalOverlay(TacticalGraph graph)
        {
            var overlayRoot = new GameObject("TacticalOverlay");
            overlayRoot.transform.SetParent(transform, false);
            _tacticalOverlayObjects.Add(overlayRoot);

            for (int i = 0; i < graph.Edges.Count; i++)
            {
                var e = graph.Edges[i];
                var a = graph.GetNode(e.NodeA);
                var b = graph.GetNode(e.NodeB);
                if (a == null || b == null) continue;

                var lineGo = new GameObject($"Edge_{e.NodeA}_{e.NodeB}");
                lineGo.transform.SetParent(overlayRoot.transform, false);
                var lr = lineGo.AddComponent<LineRenderer>();
                lr.sharedMaterial = _matLine;
                lr.positionCount = 2;
                lr.SetPosition(0, a.Position.ToUnity() + Vector3.up * 0.4f);
                lr.SetPosition(1, b.Position.ToUnity() + Vector3.up * 0.4f);
                lr.startWidth = e.RequiresHighMobility ? 0.18f : 0.30f;
                lr.endWidth = lr.startWidth;
                Color c = e.RequiresHighMobility
                    ? new Color(0.18f, 0.90f, 0.95f, 0.85f)
                    : e.BlocksLineOfSight
                        ? new Color(0.95f, 0.65f, 0.18f, 0.75f)
                        : new Color(0.25f, 0.55f, 0.95f, 0.75f);
                lr.startColor = c;
                lr.endColor = c;
            }
        }

        public void SetTacticalLayerVisible(bool visible)
        {
            _tacticalLayerVisible = visible;
            for (int i = 0; i < _tacticalOverlayObjects.Count; i++)
            {
                if (_tacticalOverlayObjects[i] != null)
                {
                    _tacticalOverlayObjects[i].SetActive(visible);
                }
            }

            // Make divider roofs translucent in Tab tactical view (GDD §7.1)
            for (int i = 0; i < _semiTransparentRoofs.Count; i++)
            {
                var r = _semiTransparentRoofs[i];
                if (r == null) continue;
                r.sharedMaterial = visible
                    ? GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.65f, 0.70f, 0.75f, 0.25f))
                    : _matWall;
            }
        }

        public bool IsTacticalLayerVisible => _tacticalLayerVisible;

        public void SyncVisuals(SimWorld world, bool highlightOpenBarriers = false, int hoveredBarrierId = -1)
        {
            // Sync Capture Point A/B ring colors based on attacker capture progress
            UpdateCaptureRing(_pointARingRenderer, world.PointA);
            UpdateCaptureRing(_pointBRingRenderer, world.PointB);

            // Sync Smoke Screen node clouds (D-006)
            for (int i = 0; i < world.Graph.Nodes.Count; i++)
            {
                var n = world.Graph.Nodes[i];
                if (_smokeClouds.TryGetValue(n.NodeId, out var cloud))
                {
                    if (cloud.activeSelf != n.IsSmoked) cloud.SetActive(n.IsSmoked);
                }
            }

            // Sync Commander / Card Barriers & open slot highlights while aiming barrier card
            for (int i = 0; i < world.Graph.Barriers.Count; i++)
            {
                var b = world.Graph.Barriers[i];
                if (!_barriers.TryGetValue(b.BarrierId, out var vis)) continue;
                if (vis.Root.activeSelf != b.IsActive)
                {
                    vis.Root.SetActive(b.IsActive);
                }
                if (b.IsActive)
                {
                    Color col = b.OwnerTeam == TeamSide.Attacker
                        ? new Color(0.22f, 0.66f, 1.0f, 0.52f)
                        : new Color(0.96f, 0.30f, 0.65f, 0.52f);
                    if (vis.WallRenderer.material.HasProperty("_BaseColor"))
                        vis.WallRenderer.material.SetColor("_BaseColor", col);
                    if (vis.WallRenderer.material.HasProperty("_Color"))
                        vis.WallRenderer.material.SetColor("_Color", col);
                }
                if (vis.EmitterRenderer != null)
                {
                    Color emitCol = new Color(0.42f, 0.48f, 0.55f);
                    if (highlightOpenBarriers && !b.IsActive)
                    {
                        float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 8f);
                        emitCol = b.BarrierId == hoveredBarrierId
                            ? new Color(1.0f, 0.92f, 0.22f)
                            : Color.Lerp(new Color(0.18f, 0.72f, 1.0f), new Color(0.65f, 0.96f, 1.0f), pulse);
                    }
                    if (vis.EmitterRenderer.material.HasProperty("_BaseColor"))
                        vis.EmitterRenderer.material.SetColor("_BaseColor", emitCol);
                    if (vis.EmitterRenderer.material.HasProperty("_Color"))
                        vis.EmitterRenderer.material.SetColor("_Color", emitCol);
                }
            }

            // Sync Airdrop sky pillar & crate (follows randomized drop node per D-006!)
            if (_airdropBeaconRoot != null)
            {
                var phase = world.Airdrop.State.Phase;
                bool showBeacon = phase == AirdropPhase.Warning || phase == AirdropPhase.Available;
                _airdropBeaconRoot.SetActive(showBeacon);
                if (showBeacon)
                {
                    var dropNode = world.Graph.GetNode(world.Airdrop.State.NodeId);
                    if (dropNode != null)
                    {
                        _airdropBeaconRoot.transform.position = dropNode.Position.ToUnity();
                    }
                    _airdropCrate.SetActive(phase == AirdropPhase.Available);
                    float pulse = 0.28f + 0.16f * Mathf.Sin(Time.unscaledTime * 5f);
                    bool isBuff = world.Airdrop.State.IsBuffDrop;
                    Color pillarCol = phase == AirdropPhase.Warning
                        ? (isBuff ? new Color(0.32f, 0.96f, 0.62f, pulse) : new Color(1.0f, 0.84f, 0.12f, pulse))
                        : (isBuff ? new Color(0.20f, 1.0f, 0.55f, 0.44f) : new Color(1.0f, 0.72f, 0.18f, 0.44f));
                    if (_airdropBeaconRenderer.material.HasProperty("_BaseColor"))
                        _airdropBeaconRenderer.material.SetColor("_BaseColor", pillarCol);
                    if (_airdropBeaconRenderer.material.HasProperty("_Color"))
                        _airdropBeaconRenderer.material.SetColor("_Color", pillarCol);
                }
            }
        }

        private static void UpdateCaptureRing(Renderer ringRenderer, CapturePointState point)
        {
            if (ringRenderer == null) return;
            Color defCol = new Color(0.95f, 0.28f, 0.26f, 0.38f);
            Color atkCol = new Color(0.18f, 0.62f, 1.0f, 0.42f);
            Color c = Color.Lerp(defCol, atkCol, point.AttackerProgress / 100f);
            if (point.IsContested)
            {
                c = Color.Lerp(c, new Color(1f, 0.85f, 0.2f, 0.5f), 0.35f + 0.25f * Mathf.Sin(Time.unscaledTime * 8f));
            }
            if (ringRenderer.material.HasProperty("_BaseColor")) ringRenderer.material.SetColor("_BaseColor", c);
            if (ringRenderer.material.HasProperty("_Color")) ringRenderer.material.SetColor("_Color", c);
        }

        private void BakeRuntimeNavMesh(Transform geoRoot)
        {
            if (_navMeshInstance.valid)
            {
                _navMeshInstance.Remove();
            }

            var sources = new List<NavMeshBuildSource>();
            var meshFilters = geoRoot.GetComponentsInChildren<MeshFilter>();
            for (int i = 0; i < meshFilters.Length; i++)
            {
                var mf = meshFilters[i];
                if (mf.sharedMesh == null) continue;
                sources.Add(new NavMeshBuildSource
                {
                    shape = NavMeshBuildSourceShape.Mesh,
                    sourceObject = mf.sharedMesh,
                    transform = mf.transform.localToWorldMatrix,
                    area = 0
                });
            }

            var settings = NavMesh.GetSettingsByID(0);
            settings.agentRadius = 0.5f;
            settings.agentHeight = 1.8f;
            settings.agentSlope = 45f;
            settings.agentClimb = 0.75f;

            var bounds = new Bounds(Vector3.zero, new Vector3(110f, 30f, 110f));
            _navMeshData = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
            if (_navMeshData != null)
            {
                _navMeshInstance = NavMesh.AddNavMeshData(_navMeshData);
            }
        }

        private void ClearExisting()
        {
            _barriers.Clear();
            _smokeClouds.Clear();
            _tacticalOverlayObjects.Clear();
            _semiTransparentRoofs.Clear();
            for (int i = transform.childCount - 1; i >= 0; i--)
            {
                Destroy(transform.GetChild(i).gameObject);
            }
        }

        private void OnDestroy()
        {
            if (_navMeshInstance.valid)
            {
                _navMeshInstance.Remove();
            }
        }

        private static GameObject CreateBox(string name, Transform parent, Vector3 pos, Vector3 scale, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = scale;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        private static GameObject CreateRamp(string name, Transform parent, Vector3 pos, Vector3 scale, float slopeXDeg, Material mat)
        {
            var go = CreateBox(name, parent, pos, scale, mat);
            go.transform.rotation = Quaternion.Euler(slopeXDeg, 0f, 0f);
            return go;
        }

        private static GameObject CreateFlatDisc(string name, Transform parent, Vector3 pos, float diameter, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = new Vector3(diameter, 0.04f, diameter);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }
    }
}
