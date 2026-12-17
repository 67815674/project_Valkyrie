using System.Collections.Generic;
using UnityEngine;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Match;
using Valkyrie.Simulation.Units;
using Valkyrie.UnityBridge.CameraRig;
using Valkyrie.UnityBridge.Core;
using Valkyrie.UnityBridge.Debug;
using Valkyrie.UnityBridge.Map;
using Valkyrie.UnityBridge.Units;

namespace Valkyrie.UnityBridge.Bootstrap
{
    /// <summary>
    /// Stage 1 Unity bridge runner hosting deterministic SimWorld, 3D greybox arena, capsule actors,
    /// combat VFX, OB Director Camera, and Inspector-tunable GDD §8.2 MVP balance knobs.
    /// </summary>
    public sealed class GreyboxMatchRunner : MonoBehaviour
    {
        [Header("Match Settings")]
        public TeamSide PlayerTeam = TeamSide.Attacker;
        public int MatchSeed = 20261215;
        public bool EnableOpponentCoachAI = true;
        public bool ShowPreMatchBoard = true;

        [Header("GDD §8.2 & D-004 MVP Tuning Overrides")]
        [Range(0.4f, 2.0f)] public float GlobalDamageScale = 1.0f;
        [Range(0.3f, 1.5f)] public float RangedDamageScale = 0.86f;
        [Range(0.5f, 2.0f)] public float MeleeDamageScale = 0.92f;
        [Range(8f, 45f)] public float RepairEnergyPerSec = 26f;
        [Range(8f, 30f)] public float FullPushDurationSec = 18f;
        [Range(6f, 24f)] public float DeploymentSlotRegenSec = 12f;
        [Range(12, 50)] public int AttackerStartingTickets = 30;

        public SimWorld World { get; private set; }
        public GreyboxArenaRuntime Arena { get; private set; }
        public OBCameraController ObCamera { get; private set; }
        public IReadOnlyDictionary<int, UnitActorView> UnitViews => _unitViews;
        public IReadOnlyList<string> RecentEventLog => _recentFeed;

        public bool IsPaused { get; private set; }
        public bool IsPreMatchOpen { get; private set; }
        public bool IsTacticalPauseOpen { get; private set; }
        public float SimSpeedScale { get; private set; } = 1.0f;
        private float _speedBeforePause = 1.0f;

        // D-006: Card aiming & drag-to-cast state
        public int SelectedCardInstanceId { get; private set; } = -1;
        public TacticalCardType SelectedCardType { get; private set; } = TacticalCardType.None;
        public bool IsAimingCard => SelectedCardInstanceId >= 0;
        public string CardAimHint { get; private set; } = string.Empty;
        private bool _hasValidAimPreview;
        private Vector3 _aimPreviewPos;
        private float _aimPreviewRadius;
        private Color _aimPreviewColor = Color.white;
        private int _aimHoveredBarrierId = -1;
        private int _aimHoveredUnitId = -1;
        private int _aimHoveredNodeId = -1;

        public float EffectiveSimSpeedScale
        {
            get
            {
                if (IsPreMatchOpen || IsPaused || IsTacticalPauseOpen) return 0f;
                if (IsAimingCard) return Mathf.Min(SimSpeedScale, 0.40f);
                return SimSpeedScale;
            }
        }

        private readonly Dictionary<int, UnitActorView> _unitViews = new Dictionary<int, UnitActorView>();
        private readonly List<SimEvent> _eventScratch = new List<SimEvent>(64);
        private readonly List<string> _recentFeed = new List<string>(16);
        private CombatVfxView _vfxView;
        private float _accumulator;

        private void Start()
        {
            EnsureSceneEnvironment();
            StartNewMatch(MatchSeed, openPreMatch: ShowPreMatchBoard);
        }

        private void EnsureSceneEnvironment()
        {
            if (Arena == null)
            {
                var arenaGo = new GameObject("GreyboxArena");
                Arena = arenaGo.AddComponent<GreyboxArenaRuntime>();
            }

            if (_vfxView == null)
            {
                var vfxGo = new GameObject("CombatVfx");
                _vfxView = vfxGo.AddComponent<CombatVfxView>();
            }

            // Ensure clean lighting
            if (FindAnyObjectByType<Light>() == null)
            {
                var lightGo = new GameObject("Directional Light");
                var light = lightGo.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.15f;
                light.color = new Color(1f, 0.98f, 0.94f);
                lightGo.transform.rotation = Quaternion.Euler(52f, -32f, 0f);
            }

            // Ensure Main Camera has OBCameraController
            Camera cam = Camera.main;
            if (cam == null)
            {
                var camGo = new GameObject("Main Camera");
                camGo.tag = "MainCamera";
                cam = camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
            }
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.14f, 0.17f, 0.22f);
            cam.farClipPlane = 300f;

            ObCamera = cam.GetComponent<OBCameraController>();
            if (ObCamera == null)
            {
                ObCamera = cam.gameObject.AddComponent<OBCameraController>();
            }
            ObCamera.Bind(this, cam);
        }

        public void StartNewMatch(int seed, UnitSpec[] playerSquad = null, bool openPreMatch = false)
        {
            MatchSeed = seed;
            _accumulator = 0f;
            _recentFeed.Clear();
            CancelCardSelection();
            IsTacticalPauseOpen = false;
            IsPreMatchOpen = openPreMatch || (ShowPreMatchBoard && playerSquad == null && !IsPreMatchOpen && World == null);
            IsPaused = IsPreMatchOpen;
            SimSpeedScale = 1.0f;

            var cfg = new SimBalanceConfig
            {
                GlobalDamageScale = GlobalDamageScale,
                RangedDamageScale = RangedDamageScale,
                MeleeDamageScale = MeleeDamageScale,
                RepairStationEnergyPerSec = RepairEnergyPerSec,
                FullPushDurationSeconds = FullPushDurationSec,
                DeploymentSlotRegenPerSec = 1f / Mathf.Max(2f, DeploymentSlotRegenSec),
                AttackerStartingTickets = AttackerStartingTickets
            };

            UnitSpec[] atkSpecs = PlayerTeam == TeamSide.Attacker
                ? (playerSquad ?? PrototypeRosterFactory.DefaultAttackerSquad())
                : PrototypeRosterFactory.DefaultAttackerSquad();
            UnitSpec[] defSpecs = PlayerTeam == TeamSide.Defender
                ? (playerSquad ?? PrototypeRosterFactory.DefaultDefenderSquad())
                : PrototypeRosterFactory.DefaultDefenderSquad();

            World = new SimWorld(cfg, attackerSquad: atkSpecs, defenderSquad: defSpecs, seed: seed);
            World.EnableDefenderCoachAI = PlayerTeam == TeamSide.Attacker && EnableOpponentCoachAI;
            World.EnableAttackerCoachAI = PlayerTeam == TeamSide.Defender && EnableOpponentCoachAI;

            Arena.BuildFromGraph(World.Graph);
            RebuildUnitViews();

            if (!IsPreMatchOpen)
            {
                // Default starter cards when bypassing pre-match board
                World.DealStarterCards(PlayerTeam, new[] { TacticalCardType.EmergencyBarrier, TacticalCardType.EmpGrenade });
                TeamSide enemyTeam = PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
                World.DealStarterCards(enemyTeam, new[] { TacticalCardType.EnergyBattery });
                ProcessSimEvents();
                PushFeed("对局开始！满情绪点击/[1-5] 激励，点击/拖拽卡牌投放，Space 战术暂停。");
            }
        }

        public void PreviewPreMatch(TeamSide team, UnitSpec[] playerSquad)
        {
            PlayerTeam = team;
            StartNewMatch(MatchSeed, playerSquad, openPreMatch: true);
        }

        public void ConfirmPreMatchAndStart(
            TeamSide playerTeam,
            UnitSpec[] playerSquad,
            MainTactic mainTactic,
            FormationPreset formation,
            GroupRole groupARole,
            GroupRole groupBRole,
            int priorityEnemySquadIndex,
            int[] markingEnemySquadIndices,
            FormationRow[] rows,
            int[] groups,
            List<TacticalCardType> starterCards)
        {
            PlayerTeam = playerTeam;
            IsPreMatchOpen = false;
            StartNewMatch(MatchSeed, playerSquad, openPreMatch: false);

            TeamSide enemyTeam = PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
            int priorityUnitId = ResolveEnemyUnitIdBySquadIndex(enemyTeam, priorityEnemySquadIndex);
            int[] markingUnitIds = new int[5] { -1, -1, -1, -1, -1 };
            if (markingEnemySquadIndices != null)
            {
                for (int i = 0; i < Mathf.Min(5, markingEnemySquadIndices.Length); i++)
                {
                    markingUnitIds[i] = ResolveEnemyUnitIdBySquadIndex(enemyTeam, markingEnemySquadIndices[i]);
                }
            }

            World.ApplyTeamTacticalConfig(PlayerTeam, mainTactic, formation, groupARole, groupBRole, priorityUnitId, markingUnitIds, rows, groups);

            if (starterCards != null && starterCards.Count > 0)
            {
                World.DealStarterCards(PlayerTeam, starterCards);
            }

            // Give AI coach 1 tactical card to start as well
            TacticalCardType aiCard = TacticalCardCatalog.RollRandomCard(World.Rng);
            World.DealStarterCards(enemyTeam, new[] { aiCard });

            IsPreMatchOpen = false;
            IsPaused = false;
            IsTacticalPauseOpen = false;
            ProcessSimEvents();
            PushFeed("战术部署完成！对局开始！");
        }

        public int ResolveEnemyUnitIdBySquadIndex(TeamSide enemyTeam, int squadIndex)
        {
            if (World == null || squadIndex < 0) return -1;
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (u.Team == enemyTeam && u.SquadIndex == squadIndex) return u.UnitId;
            }
            return -1;
        }

        public int FindSquadIndexByUnitId(TeamSide team, int unitId)
        {
            if (World == null || unitId < 0) return -1;
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (u.Team == team && u.UnitId == unitId) return u.SquadIndex;
            }
            return -1;
        }

        private void RebuildUnitViews()
        {
            foreach (var kv in _unitViews)
            {
                if (kv.Value != null) Destroy(kv.Value.gameObject);
            }
            _unitViews.Clear();

            var root = GameObject.Find("UnitActorsRoot") ?? new GameObject("UnitActorsRoot");
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                var go = new GameObject();
                go.transform.SetParent(root.transform, false);
                var view = go.AddComponent<UnitActorView>();
                view.Initialize(u);
                _unitViews[u.UnitId] = view;
            }
        }

        private void Update()
        {
            if (World == null) return;

            // Live Inspector balance sync for quick MVP tuning
            World.Config.GlobalDamageScale = GlobalDamageScale;
            World.Config.RangedDamageScale = RangedDamageScale;
            World.Config.MeleeDamageScale = MeleeDamageScale;
            World.Config.RepairStationEnergyPerSec = RepairEnergyPerSec;
            World.Config.FullPushDurationSeconds = FullPushDurationSec;
            World.Config.DeploymentSlotRegenPerSec = 1f / Mathf.Max(2f, DeploymentSlotRegenSec);

            float effectiveScale = EffectiveSimSpeedScale;
            float scaledDt = Mathf.Min(Time.unscaledDeltaTime, 0.1f) * effectiveScale;
            _accumulator += scaledDt;

            float step = World.Config.FixedStepSeconds;
            int maxSteps = 6;
            while (_accumulator >= step && maxSteps-- > 0)
            {
                World.Tick(step);
                _accumulator -= step;
                ProcessSimEvents();
            }

            // Sync visual actors, arena state & AR tactical guide lines
            Camera cam = Camera.main;
            var playerCmd = PlayerCommands;
            int priorityId = playerCmd != null ? playerCmd.PriorityTargetUnitId : -1;
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (_unitViews.TryGetValue(u.UnitId, out var view))
                {
                    view.Sync(u, cam, scaledDt, isPriorityTarget: u.Team != PlayerTeam && u.UnitId == priorityId);
                }
            }

            bool highlightBarriers = IsAimingCard && SelectedCardType == TacticalCardType.EmergencyBarrier;
            Arena.SyncVisuals(World, highlightOpenBarriers: highlightBarriers, hoveredBarrierId: _aimHoveredBarrierId);
            _vfxView.RenderCardPreview(IsAimingCard && _hasValidAimPreview, _aimPreviewPos, _aimPreviewRadius, _aimPreviewColor);
            _vfxView.TickAndRenderTacticalLines(World, PlayerTeam, Time.unscaledDeltaTime);
        }

        private void ProcessSimEvents()
        {
            World.Events.DrainTo(_eventScratch);
            for (int i = 0; i < _eventScratch.Count; i++)
            {
                var e = _eventScratch[i];
                switch (e.Type)
                {
                    case SimEventType.ShotFired:
                    {
                        Color col = e.Team == TeamSide.Attacker
                            ? new Color(0.28f, 0.85f, 1.0f, 0.85f)
                            : new Color(1.0f, 0.34f, 0.30f, 0.85f);
                        _vfxView.SpawnBeam(e.FromPos.ToUnity(), e.ToPos.ToUnity(), col, 0.07f, 0.14f);
                        break;
                    }

                    case SimEventType.MeleeSlash:
                    {
                        Color col = e.Team == TeamSide.Attacker
                            ? new Color(0.32f, 0.96f, 1.0f, 1.0f)
                            : new Color(1.0f, 0.45f, 0.18f, 1.0f);
                        _vfxView.SpawnMeleeSlash(e.FromPos.ToUnity(), e.ToPos.ToUnity(), col);
                        if (_unitViews.TryGetValue(e.SourceUnitId, out var attackerView))
                        {
                            attackerView.TriggerMeleeLunge();
                        }
                        break;
                    }

                    case SimEventType.UnitDodged:
                    {
                        Color col = e.Team == TeamSide.Attacker
                            ? new Color(0.40f, 0.92f, 1.0f, 0.9f)
                            : new Color(1.0f, 0.56f, 0.45f, 0.9f);
                        _vfxView.SpawnDodgeTrail(e.FromPos.ToUnity(), e.ToPos.ToUnity(), col);
                        if (_unitViews.TryGetValue(e.SourceUnitId, out var dodgerView))
                        {
                            dodgerView.TriggerDodgeFlash();
                        }
                        break;
                    }

                    case SimEventType.SkillTriggered:
                    {
                        Color col = e.Team == TeamSide.Attacker
                            ? new Color(0.35f, 1.0f, 0.92f, 1.0f)
                            : new Color(1.0f, 0.56f, 0.16f, 1.0f);
                        if (Vector3.Distance(e.FromPos.ToUnity(), e.ToPos.ToUnity()) > 0.5f)
                        {
                            _vfxView.SpawnBeam(e.FromPos.ToUnity(), e.ToPos.ToUnity(), col, 0.24f, 0.35f);
                        }
                        PushFeed(e.Message);
                        break;
                    }

                    case SimEventType.ReasonBubble:
                    {
                        if (_unitViews.TryGetValue(e.SourceUnitId, out var view))
                        {
                            view.ShowReasonBubble(e.Message, 2.8f);
                        }
                        break;
                    }

                    case SimEventType.UnitInspired:
                    {
                        if (_unitViews.TryGetValue(e.SourceUnitId, out var insView))
                        {
                            insView.TriggerInspireFlash();
                        }
                        _vfxView.SpawnRingBurst(e.ToPos.ToUnity(), 4.5f, new Color(1.0f, 0.92f, 0.25f, 1.0f), 0.7f);
                        PushFeed(e.Message);
                        break;
                    }

                    case SimEventType.CardPlayed:
                    {
                        var cType = (TacticalCardType)e.NodeOrSlotId;
                        var spec = TacticalCardCatalog.Get(cType);
                        float rad = spec != null ? spec.PreviewRadius : 5f;
                        Color col = spec != null ? new Color(spec.ColorR, spec.ColorG, spec.ColorB, 0.95f) : Color.white;
                        _vfxView.SpawnRingBurst(e.ToPos.ToUnity(), rad, col, 0.75f);
                        PushFeed(e.Message);
                        break;
                    }

                    case SimEventType.PlaybookPhaseChanged:
                    {
                        if (!string.IsNullOrEmpty(e.Message) && e.Message.StartsWith("★"))
                        {
                            _vfxView.SpawnRingBurst(e.ToPos.ToUnity(), 12f, new Color(1.0f, 0.28f, 0.16f, 0.95f), 0.8f);
                        }
                        PushFeed(e.Message);
                        break;
                    }

                    case SimEventType.EmotionReady:
                    case SimEventType.CardDealt:
                    case SimEventType.TeamBuffApplied:
                    case SimEventType.SmokeDeployed:
                    case SimEventType.BarrierSpawned:
                    case SimEventType.BarrierDestroyed:
                    case SimEventType.AirdropWarned:
                    case SimEventType.AirdropSpawned:
                    case SimEventType.AirdropPicked:
                    case SimEventType.AirdropDelivered:
                    case SimEventType.TempoAutoReverted:
                    case SimEventType.SynergyWindowTriggered:
                    case SimEventType.PointOwnerChanged:
                    case SimEventType.UnitEjected:
                    case SimEventType.MatchEnded:
                        PushFeed(e.Message);
                        break;

                    case SimEventType.CrossfireTriggered:
                        break;
                }
            }
        }

        private void PushFeed(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return;
            _recentFeed.Add($"[{World?.MatchTime ?? 0f:F0}s] {msg}");
            if (_recentFeed.Count > 6)
            {
                _recentFeed.RemoveAt(0);
            }
        }

        // --- Public Tactical Command API for HUD & Camera ---

        public TeamCommandState PlayerCommands => World?.GetCommands(PlayerTeam);

        public void SetFocus(StrategicFocus focus)
        {
            if (World == null) return;
            if (PlayerCommands.TrySetFocus(focus))
            {
                World.RunAiDecisionPass();
                string label = focus == StrategicFocus.FocusA ? "聚焦 A 点"
                    : focus == StrategicFocus.FocusB ? "聚焦 B 点"
                    : "双线拉扯";
                PushFeed($"战略焦点 → {label}");
            }
        }

        public void SetAirdropPriority(bool active)
        {
            if (World == null) return;
            if (PlayerCommands.TrySetAirdropPriority(active, World.Airdrop.State.IsWarningOrAvailable))
            {
                World.RunAiDecisionPass();
                PushFeed(active ? "战略焦点 → 空投优先" : "取消空投优先");
            }
        }

        public void SetSynergy(SynergyPolicy policy)
        {
            if (World == null) return;
            if (PlayerCommands.TrySetSynergy(policy, World.Config))
            {
                World.RunAiDecisionPass();
                string label = policy == SynergyPolicy.ProtectCore ? "抱团护核"
                    : policy == SynergyPolicy.SyncBurst ? "同步集火"
                    : "诱敌口袋";
                PushFeed($"协同方针 → 【{label}】");
            }
        }

        public void SetTempo(TempoLevel tempo)
        {
            if (World == null) return;
            if (PlayerCommands.TrySetTempo(tempo, World.Config, World.Units))
            {
                World.RunAiDecisionPass();
                string label = tempo == TempoLevel.EmergencyRetreat ? "1. 紧急撤退"
                    : tempo == TempoLevel.ProbeRegroup ? "2. 集结试探"
                    : tempo == TempoLevel.NormalSkirmish ? "3. 常规拉锯"
                    : "4. 全军强开";
                PushFeed($"进退节奏 → 【{label}】");
            }
        }

        public void SetUnitStance(int squadIndex, StanceSlot stance)
        {
            if (World == null) return;
            var unit = GetPlayerUnitBySquadIndex(squadIndex);
            if (unit == null) return;
            if (PlayerCommands.TrySetUnitStance(unit, stance, World.Config))
            {
                World.RunAiDecisionPass();
                PushFeed($"{unit.Spec.DisplayName} 单兵指令 → 【{unit.GetActiveStanceSpec().Name}】");
            }
        }

        public void ToggleUnitRearguard(int squadIndex)
        {
            if (World == null) return;
            var unit = GetPlayerUnitBySquadIndex(squadIndex);
            if (unit == null) return;
            if (PlayerCommands.ToggleRearguardDuringRetreat(unit))
            {
                World.RunAiDecisionPass();
                PushFeed(unit.HoldRearguardOverride
                    ? $"{unit.Spec.DisplayName} 放飞留守断后！"
                    : $"{unit.Spec.DisplayName} 恢复紧急撤退");
            }
        }

        public UnitState GetPlayerUnitBySquadIndex(int squadIndex)
        {
            if (World == null) return null;
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (u.Team == PlayerTeam && u.SquadIndex == squadIndex) return u;
            }
            return null;
        }

        public UnitState GetUnitByTeamAndSquadIndex(TeamSide team, int squadIndex)
        {
            if (World == null) return null;
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (u.Team == team && u.SquadIndex == squadIndex) return u;
            }
            return null;
        }

        public bool InspirePlayerUnit(int squadIndex)
        {
            if (World == null || IsPreMatchOpen) return false;
            var u = GetPlayerUnitBySquadIndex(squadIndex);
            if (u == null) return false;
            bool ok = World.TryInspireUnit(PlayerTeam, u.UnitId);
            if (ok)
            {
                ProcessSimEvents();
            }
            return ok;
        }

        public void SelectCard(int instanceId)
        {
            if (World == null || IsPreMatchOpen || IsTacticalPauseOpen) return;
            var cmd = PlayerCommands;
            for (int i = 0; i < cmd.CardHand.Count; i++)
            {
                if (cmd.CardHand[i].InstanceId == instanceId)
                {
                    if (SelectedCardInstanceId == instanceId)
                    {
                        CancelCardSelection();
                        return;
                    }
                    SelectedCardInstanceId = instanceId;
                    SelectedCardType = cmd.CardHand[i].Type;
                    var spec = TacticalCardCatalog.Get(SelectedCardType);
                    _aimPreviewRadius = spec != null ? spec.PreviewRadius : 5f;
                    _aimPreviewColor = spec != null ? new Color(spec.ColorR, spec.ColorG, spec.ColorB, 0.95f) : Color.white;
                    CardAimHint = spec != null
                        ? $"瞄准【{spec.Name}】({spec.ShortTag})：点击 3D 战场释放 · 右键/Esc 取消"
                        : string.Empty;
                    _hasValidAimPreview = false;
                    return;
                }
            }
        }

        public void CancelCardSelection()
        {
            SelectedCardInstanceId = -1;
            SelectedCardType = TacticalCardType.None;
            CardAimHint = string.Empty;
            _hasValidAimPreview = false;
            _aimHoveredBarrierId = -1;
            _aimHoveredUnitId = -1;
            _aimHoveredNodeId = -1;
            if (_vfxView != null) _vfxView.RenderCardPreview(false, Vector3.zero, 1f, Color.white);
        }

        public void UpdateCardAimHover(Vector2 screenPos, bool pointerOverUi)
        {
            if (!IsAimingCard || World == null || pointerOverUi)
            {
                _hasValidAimPreview = false;
                return;
            }
            Camera cam = Camera.main;
            if (cam == null) return;

            Ray ray = cam.ScreenPointToRay(screenPos);
            _aimHoveredBarrierId = -1;
            _aimHoveredUnitId = -1;
            _aimHoveredNodeId = -1;

            // Check direct unit hit for friendly-unit cards
            if (SelectedCardType == TacticalCardType.EnergyBattery)
            {
                if (Physics.Raycast(ray, out RaycastHit unitHit, 260f))
                {
                    var uv = unitHit.collider.GetComponentInParent<UnitActorView>();
                    if (uv != null && uv.Team == PlayerTeam)
                    {
                        var u = World.GetUnit(uv.UnitId);
                        if (u != null && u.IsAlive)
                        {
                            _aimHoveredUnitId = u.UnitId;
                            _aimPreviewPos = u.Position.ToUnity();
                            _hasValidAimPreview = true;
                            return;
                        }
                    }
                }
            }

            // Ground plane / collider hit
            Vector3 worldPoint;
            if (Physics.Raycast(ray, out RaycastHit hit, 260f))
            {
                worldPoint = hit.point;
            }
            else
            {
                var plane = new Plane(Vector3.up, Vector3.zero);
                if (!plane.Raycast(ray, out float enter))
                {
                    _hasValidAimPreview = false;
                    return;
                }
                worldPoint = ray.GetPoint(enter);
            }

            var simPos = worldPoint.ToSim();
            if (SelectedCardType == TacticalCardType.EmergencyBarrier)
            {
                var barrier = World.Graph.FindNearestAvailableBarrier(simPos);
                if (barrier != null)
                {
                    _aimHoveredBarrierId = barrier.BarrierId;
                    _aimPreviewPos = barrier.Center.ToUnity();
                    _aimPreviewRadius = barrier.Width * 0.52f;
                    _hasValidAimPreview = true;
                }
                else
                {
                    _hasValidAimPreview = false;
                }
            }
            else if (SelectedCardType == TacticalCardType.SmokeScreen)
            {
                var node = World.Graph.FindClosestNode(simPos);
                if (node != null)
                {
                    _aimHoveredNodeId = node.NodeId;
                    _aimPreviewPos = node.Position.ToUnity();
                    _aimPreviewRadius = node.Radius * 1.05f;
                    _hasValidAimPreview = true;
                }
                else
                {
                    _hasValidAimPreview = false;
                }
            }
            else if (SelectedCardType == TacticalCardType.EnergyBattery)
            {
                // Snap preview to nearest alive friendly unit
                UnitState best = null;
                float bestDist = float.PositiveInfinity;
                for (int i = 0; i < World.Units.Count; i++)
                {
                    var u = World.Units[i];
                    if (!u.IsAlive || u.Team != PlayerTeam) continue;
                    float d = SimVec3.FlatDistance(u.Position, simPos);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = u;
                    }
                }
                if (best != null)
                {
                    _aimHoveredUnitId = best.UnitId;
                    _aimPreviewPos = best.Position.ToUnity();
                    _hasValidAimPreview = true;
                }
            }
            else
            {
                _aimPreviewPos = worldPoint;
                _hasValidAimPreview = true;
            }
        }

        public bool TryPlaySelectedCardOnUnit(int unitId)
        {
            if (!IsAimingCard || World == null) return false;
            var u = World.GetUnit(unitId);
            if (u == null || !u.IsAlive) return false;
            bool ok = World.TryPlayCard(PlayerTeam, SelectedCardInstanceId, u.Position, targetUnitId: unitId);
            if (ok) ProcessSimEvents();
            CancelCardSelection();
            return ok;
        }

        public bool TryPlaySelectedCardAtScreenPos(Vector2 screenPos)
        {
            if (!IsAimingCard || World == null) return false;
            UpdateCardAimHover(screenPos, pointerOverUi: false);
            if (!_hasValidAimPreview)
            {
                CancelCardSelection();
                return false;
            }

            bool ok = World.TryPlayCard(PlayerTeam, SelectedCardInstanceId, _aimPreviewPos.ToSim(),
                targetUnitId: _aimHoveredUnitId, targetBarrierId: _aimHoveredBarrierId, targetNodeId: _aimHoveredNodeId);
            if (ok)
            {
                ProcessSimEvents();
            }
            CancelCardSelection();
            return ok;
        }

        public void ToggleTacticalPause()
        {
            if (IsPreMatchOpen || World == null || World.IsMatchOver) return;
            CancelCardSelection();
            IsTacticalPauseOpen = !IsTacticalPauseOpen;
            IsPaused = IsTacticalPauseOpen;
        }

        public void ApplyLiveTactics(
            MainTactic mainTactic,
            GroupRole groupARole,
            GroupRole groupBRole,
            int priorityEnemySquadIndex,
            int[] markingEnemySquadIndices,
            FormationRow[] rows,
            int[] groups)
        {
            if (World == null) return;
            TeamSide enemyTeam = PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
            int priorityUnitId = ResolveEnemyUnitIdBySquadIndex(enemyTeam, priorityEnemySquadIndex);
            int[] markingUnitIds = new int[5] { -1, -1, -1, -1, -1 };
            if (markingEnemySquadIndices != null)
            {
                for (int i = 0; i < Mathf.Min(5, markingEnemySquadIndices.Length); i++)
                {
                    markingUnitIds[i] = ResolveEnemyUnitIdBySquadIndex(enemyTeam, markingEnemySquadIndices[i]);
                }
            }
            World.ApplyTeamTacticalConfig(PlayerTeam, mainTactic, PlayerCommands.Formation, groupARole, groupBRole,
                priorityUnitId, markingUnitIds, rows, groups);
            ProcessSimEvents();
            PushFeed("战术暂停调整已生效！");
        }

        public void TriggerEmergencyRetreat()
        {
            if (World == null || IsPreMatchOpen) return;
            var cmd = PlayerCommands;
            if (cmd.Tempo == TempoLevel.EmergencyRetreat)
            {
                cmd.ForceAutoRevertTempo(TempoLevel.NormalSkirmish, World.Units);
                World.RunAiDecisionPass();
                PushFeed("取消紧急撤退，恢复常规交战");
                return;
            }
            // Allow emergency retreat directly even if slot is recharging, ensuring responsive safety valve
            cmd.DeploymentSlots = Mathf.Max(cmd.DeploymentSlots, World.Config.ExtremeTempoSlotCost);
            SetTempo(TempoLevel.EmergencyRetreat);
        }

        public void TogglePause()
        {
            ToggleTacticalPause();
        }

        public void ToggleSlowMo()
        {
            if (IsPreMatchOpen || IsTacticalPauseOpen) return;
            IsPaused = false;
            SimSpeedScale = Mathf.Approximately(SimSpeedScale, 0.5f) ? 1.0f : 0.5f;
            _speedBeforePause = SimSpeedScale;
        }

        public void SetSpeedScale(float scale)
        {
            if (IsPreMatchOpen) return;
            IsTacticalPauseOpen = false;
            IsPaused = false;
            SimSpeedScale = Mathf.Clamp(scale, 0.25f, 3.0f);
            _speedBeforePause = SimSpeedScale;
        }

        public void RestartMatch()
        {
            IsPreMatchOpen = false;
            StartNewMatch(MatchSeed + 1, openPreMatch: ShowPreMatchBoard);
        }
    }
}
