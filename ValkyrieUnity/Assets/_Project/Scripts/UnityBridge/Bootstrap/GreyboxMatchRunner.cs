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
        public float SimSpeedScale { get; private set; } = 1.0f;
        private float _speedBeforePause = 1.0f;

        private readonly Dictionary<int, UnitActorView> _unitViews = new Dictionary<int, UnitActorView>();
        private readonly List<SimEvent> _eventScratch = new List<SimEvent>(64);
        private readonly List<string> _recentFeed = new List<string>(16);
        private CombatVfxView _vfxView;
        private float _accumulator;

        private void Start()
        {
            EnsureSceneEnvironment();
            StartNewMatch(MatchSeed);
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

        public void StartNewMatch(int seed)
        {
            MatchSeed = seed;
            _accumulator = 0f;
            _recentFeed.Clear();
            IsPaused = false;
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

            World = new SimWorld(cfg, seed: seed);
            World.EnableDefenderCoachAI = PlayerTeam == TeamSide.Attacker && EnableOpponentCoachAI;
            World.EnableAttackerCoachAI = PlayerTeam == TeamSide.Defender && EnableOpponentCoachAI;

            Arena.BuildFromGraph(World.Graph);
            RebuildUnitViews();
            PushFeed("对局开始！点击 3D 据点或底部战术面板下达指令。");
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

            float effectiveScale = IsPaused ? 0f : SimSpeedScale;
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
            for (int i = 0; i < World.Units.Count; i++)
            {
                var u = World.Units[i];
                if (_unitViews.TryGetValue(u.UnitId, out var view))
                {
                    view.Sync(u, cam, scaledDt);
                }
            }

            Arena.SyncVisuals(World);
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

        public void TogglePause()
        {
            IsPaused = !IsPaused;
            if (!IsPaused && SimSpeedScale <= 0.01f)
            {
                SimSpeedScale = _speedBeforePause;
            }
        }

        public void ToggleSlowMo()
        {
            IsPaused = false;
            SimSpeedScale = Mathf.Approximately(SimSpeedScale, 0.5f) ? 1.0f : 0.5f;
            _speedBeforePause = SimSpeedScale;
        }

        public void SetSpeedScale(float scale)
        {
            IsPaused = false;
            SimSpeedScale = Mathf.Clamp(scale, 0.25f, 3.0f);
            _speedBeforePause = SimSpeedScale;
        }

        public void RestartMatch()
        {
            StartNewMatch(MatchSeed + 1);
        }
    }
}
