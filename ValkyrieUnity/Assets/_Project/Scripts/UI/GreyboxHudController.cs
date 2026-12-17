using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Valkyrie.Simulation.Combat;
using Valkyrie.Simulation.Commands;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Units;
using Valkyrie.UnityBridge.Bootstrap;
using Valkyrie.UnityBridge.Core;

namespace Valkyrie.UI
{
    /// <summary>
    /// Streamlined D-006 HUD:
    /// - Top Center: Point A/B progress, Tickets, Clock, Focus buttons, dynamic Airdrop toggle, Playbook & Buff strip
    /// - Bottom Left: 5 sleek Valkyrie cards (Energy + Shield + Caution + Emotion bar; click or 1-5 to Inspire at 100%)
    /// - Bottom Center: Tactical Item Card Hand (up to 4 cards, click or drag to cast with 0.4x slow-mo aim)
    /// - Bottom Right: Tactical Pause (Space), Emergency Retreat, Speed scale, Tactical Tab, Restart
    /// - Pre-Match Board: 5v5 squad/side, formation preset & rows, A/B tactical groups & roles, main tactic, priority target, man-marking, 1-2 starter cards
    /// - Tactical Pause Overlay: Live adjustments to main tactic, priority target, group roles/membership, rows, and man-marking.
    /// </summary>
    public sealed class GreyboxHudController : MonoBehaviour
    {
        private const int MaxUnitCards = 5;
        private const int MaxHandSlots = 4;

        private sealed class CardDragHandler : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
        {
            public Func<int> GetInstanceId;
            public GreyboxMatchRunner Runner;
            private bool _dragging;

            public void OnBeginDrag(PointerEventData eventData)
            {
                if (Runner == null || GetInstanceId == null) return;
                int id = GetInstanceId();
                if (id < 0) return;
                _dragging = true;
                if (Runner.SelectedCardInstanceId != id)
                {
                    Runner.SelectCard(id);
                }
            }

            public void OnDrag(PointerEventData eventData)
            {
                if (!_dragging || Runner == null) return;
                Runner.UpdateCardAimHover(eventData.position, pointerOverUi: eventData.position.y <= Screen.height * 0.16f);
            }

            public void OnEndDrag(PointerEventData eventData)
            {
                if (!_dragging || Runner == null) return;
                _dragging = false;
                if (eventData.position.y > Screen.height * 0.16f)
                {
                    Runner.TryPlaySelectedCardAtScreenPos(eventData.position);
                }
            }
        }

        private GreyboxMatchRunner _runner;
        private Font _font;

        // Top Bar
        private Image _barAFill;
        private Image _barBFill;
        private Text _pointAText;
        private Text _pointBText;
        private Text _ticketsText;
        private Text _clockText;
        private Button _btnFocusA;
        private Button _btnSplit;
        private Button _btnFocusB;
        private Button _btnAirdropPriority;
        private Text _airdropBtnText;
        private Text _playbookStripText;
        private Text _buffStripText;

        // Aim banner
        private GameObject _aimBanner;
        private Text _aimBannerText;

        // Bottom Left: 5 Unit Emotion Cards
        private sealed class UnitCardRefs
        {
            public GameObject Root;
            public Image Bg;
            public Text HeaderText;
            public Text GroupRowText;
            public Image EnergyFill;
            public Image ShieldFill;
            public RectTransform CautionTick;
            public Text EnergyLabel;
            public Image EmotionFill;
            public Text EmotionLabel;
            public Text StatusText;
        }
        private readonly UnitCardRefs[] _unitCards = new UnitCardRefs[MaxUnitCards];

        // Bottom Center: Tactical Card Hand
        private sealed class HandCardRefs
        {
            public GameObject Root;
            public RectTransform Rect;
            public Image Bg;
            public Image AccentBar;
            public Text NameText;
            public Text TagText;
            public Text DescText;
            public Text HintText;
            public int BoundInstanceId = -1;
            public Vector2 BasePos;
        }
        private readonly HandCardRefs[] _handCards = new HandCardRefs[MaxHandSlots];
        private Text _handEmptyText;

        // Bottom Right Controls
        private Text _pauseBtnText;
        private Button _btnRetreat;
        private Button _btnSpeed05;
        private Button _btnSpeed10;
        private Button _btnSpeed15;
        private Button _btnSpeed20;
        private Button _btnTacticalTab;

        // Feed & Summary
        private Text _feedText;
        private GameObject _summaryPanel;
        private Text _summaryTitle;
        private Text _summaryBody;

        // Pre-Match Board
        private GameObject _preMatchPanel;
        private TeamSide _pmTeam = TeamSide.Attacker;
        private readonly int[] _pmProtoIndices = { 0, 1, 2, 3, 4 };
        private FormationPreset _pmFormation = FormationPreset.Balanced;
        private readonly FormationRow[] _pmRows = { FormationRow.Front, FormationRow.Back, FormationRow.Front, FormationRow.Back, FormationRow.Mid };
        private readonly int[] _pmGroups = { 0, 1, 0, 1, 0 };
        private readonly int[] _pmMarkEnemyIdx = { -1, -1, -1, -1, -1 };
        private MainTactic _pmMainTactic = MainTactic.BalancedSkirmish;
        private GroupRole _pmGroupARole = GroupRole.FrontlinePressure;
        private GroupRole _pmGroupBRole = GroupRole.FlankAmbush;
        private int _pmPriorityEnemyIdx = -1;
        private readonly List<TacticalCardType> _pmStarterCards = new List<TacticalCardType> { TacticalCardType.EmergencyBarrier, TacticalCardType.EmpGrenade };

        private Button _pmBtnAtk;
        private Button _pmBtnDef;
        private readonly Button[] _pmPresetBtns = new Button[4];
        private readonly Text[] _pmRowUnitLabels = new Text[5];
        private readonly Text[] _pmRowPosLabels = new Text[5];
        private readonly Button[] _pmRowGrpBtns = new Button[5];
        private readonly Text[] _pmRowMarkLabels = new Text[5];
        private readonly Button[] _pmTacticBtns = new Button[3];
        private Text _pmGroupARoleText;
        private Text _pmGroupBRoleText;
        private readonly Button[] _pmPriorityBtns = new Button[6]; // 0=Auto, 1..5=enemy
        private Text _pmCardCountText;
        private readonly Text[] _pmCardPickLabels = new Text[4];
        private readonly Button[] _pmCardRemoveBtns = new Button[4];
        private Button _pmStartBtn;

        // Tactical Pause Panel
        private GameObject _pausePanel;
        private readonly Button[] _tpTacticBtns = new Button[3];
        private Text _tpGroupARoleText;
        private Text _tpGroupBRoleText;
        private readonly Button[] _tpPriorityBtns = new Button[6];
        private readonly Text[] _tpRowUnitLabels = new Text[5];
        private readonly Text[] _tpRowPosLabels = new Text[5];
        private readonly Button[] _tpRowGrpBtns = new Button[5];
        private readonly Text[] _tpRowMarkLabels = new Text[5];

        private bool _wasPreMatchVisible;
        private bool _wasPauseVisible;

        private GUIStyle _bubbleStyle;
        private GUIStyle _nameTagStyle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBootstrapIfMissing()
        {
            var runner = FindAnyObjectByType<GreyboxMatchRunner>();
            if (runner == null)
            {
                var bootGo = new GameObject("ValkyrieGreyboxBootstrap");
                runner = bootGo.AddComponent<GreyboxMatchRunner>();
                bootGo.AddComponent<GreyboxHudController>();
            }
            else if (FindAnyObjectByType<GreyboxHudController>() == null)
            {
                runner.gameObject.AddComponent<GreyboxHudController>();
            }
        }

        private void Start()
        {
            _runner = FindAnyObjectByType<GreyboxMatchRunner>();
            _font = GreyboxMaterialUtil.GetCjkReadableFont(16);
            EnsureEventSystem();
            BuildHudCanvas();
            if (_runner != null)
            {
                _pmTeam = _runner.PlayerTeam;
                SyncPreMatchDefaultsFromPreset(_pmFormation);
            }
        }

        private static void EnsureEventSystem()
        {
            var es = FindAnyObjectByType<EventSystem>();
            if (es == null)
            {
                var esGo = new GameObject("EventSystem");
                es = esGo.AddComponent<EventSystem>();
                esGo.AddComponent<InputSystemUIInputModule>();
            }
            else if (es.GetComponent<InputSystemUIInputModule>() == null)
            {
                var legacy = es.GetComponent<StandaloneInputModule>();
                if (legacy != null) Destroy(legacy);
                es.gameObject.AddComponent<InputSystemUIInputModule>();
            }
        }

        private void BuildHudCanvas()
        {
            var canvasGo = new GameObject("GreyboxHUDCanvas");
            canvasGo.transform.SetParent(transform, false);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;

            var scaler = canvasGo.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            canvasGo.AddComponent<GraphicRaycaster>();
            var root = canvasGo.GetComponent<RectTransform>();

            BuildTopBar(root);
            BuildTopRightFeed(root);
            BuildAimBanner(root);
            BuildBottomLeftUnitCards(root);
            BuildBottomCenterCardHand(root);
            BuildBottomRightControls(root);
            BuildTacticalPausePanel(root);
            BuildPreMatchPanel(root);
            BuildSummaryOverlay(root);
        }

        private void BuildTopBar(RectTransform root)
        {
            var panel = CreatePanel("TopBar", root, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -10f), new Vector2(880f, 120f), new Color(0.08f, 0.10f, 0.14f, 0.88f));
            panel.pivot = new Vector2(0.5f, 1f);

            _pointAText = CreateText("PointAText", panel, new Vector2(16f, -6f), new Vector2(220f, 24f), "据点 A (守方)", 16, TextAnchor.MiddleLeft);
            var barABg = CreatePanel("BarABg", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -32f), new Vector2(220f, 14f), new Color(0.75f, 0.22f, 0.24f, 0.9f));
            barABg.pivot = new Vector2(0f, 1f);
            var barAFillRt = CreatePanel("BarAFill", barABg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, Vector2.zero, new Color(0.20f, 0.65f, 1.0f, 1f));
            barAFillRt.pivot = new Vector2(0f, 0.5f);
            _barAFill = barAFillRt.GetComponent<Image>();

            _ticketsText = CreateText("TicketsText", panel, new Vector2(250f, -4f), new Vector2(380f, 28f), "进攻兵力: 30 / 30", 20, TextAnchor.MiddleCenter);
            _ticketsText.color = new Color(0.45f, 0.88f, 1f);
            _clockText = CreateText("ClockText", panel, new Vector2(250f, -28f), new Vector2(380f, 22f), "剩余 05:00", 14, TextAnchor.MiddleCenter);
            _clockText.color = new Color(0.86f, 0.90f, 0.95f);

            _pointBText = CreateText("PointBText", panel, new Vector2(644f, -6f), new Vector2(220f, 24f), "据点 B (守方)", 16, TextAnchor.MiddleRight);
            var barBBg = CreatePanel("BarBBg", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(644f, -32f), new Vector2(220f, 14f), new Color(0.75f, 0.22f, 0.24f, 0.9f));
            barBBg.pivot = new Vector2(0f, 1f);
            var barBFillRt = CreatePanel("BarBFill", barBBg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, Vector2.zero, new Color(0.20f, 0.65f, 1.0f, 1f));
            barBFillRt.pivot = new Vector2(0f, 0.5f);
            _barBFill = barBFillRt.GetComponent<Image>();

            _btnFocusA = CreateButton("BtnFocusA", panel, new Vector2(150f, -54f), new Vector2(142f, 30f), "聚焦 A 点", () => _runner?.SetFocus(StrategicFocus.FocusA));
            _btnSplit = CreateButton("BtnSplit", panel, new Vector2(302f, -54f), new Vector2(142f, 30f), "双线拉扯", () => _runner?.SetFocus(StrategicFocus.SplitPush));
            _btnFocusB = CreateButton("BtnFocusB", panel, new Vector2(454f, -54f), new Vector2(142f, 30f), "聚焦 B 点", () => _runner?.SetFocus(StrategicFocus.FocusB));

            _btnAirdropPriority = CreateButton("BtnAirdrop", panel, new Vector2(610f, -54f), new Vector2(254f, 30f), "★ 空投优先", () =>
            {
                if (_runner == null || _runner.World == null) return;
                _runner.SetAirdropPriority(!_runner.PlayerCommands.AirdropPriorityActive);
            });
            _airdropBtnText = _btnAirdropPriority.GetComponentInChildren<Text>();
            _btnAirdropPriority.gameObject.SetActive(false);

            _playbookStripText = CreateText("PlaybookStrip", panel, new Vector2(16f, -90f), new Vector2(480f, 24f), "主战术: 常规拉锯", 14, TextAnchor.MiddleLeft);
            _playbookStripText.color = new Color(1.0f, 0.88f, 0.45f);

            _buffStripText = CreateText("BuffStrip", panel, new Vector2(500f, -90f), new Vector2(364f, 24f), "", 14, TextAnchor.MiddleRight);
            _buffStripText.color = new Color(0.38f, 1.0f, 0.68f);
        }

        private void BuildTopRightFeed(RectTransform root)
        {
            var feedPanel = CreatePanel("TacticalFeed", root, new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-14f, -12f), new Vector2(410f, 152f), new Color(0.07f, 0.09f, 0.13f, 0.74f));
            feedPanel.pivot = new Vector2(1f, 1f);

            var title = CreateText("FeedTitle", feedPanel, new Vector2(10f, -6f), new Vector2(390f, 20f),
                "实况 | WASD平移 右键旋转 1-5激励 Space战术暂停 Tab战术层", 12, TextAnchor.MiddleLeft);
            title.color = new Color(0.68f, 0.82f, 0.96f);

            _feedText = CreateText("FeedBody", feedPanel, new Vector2(10f, -26f), new Vector2(390f, 120f), "", 13, TextAnchor.UpperLeft);
            _feedText.color = new Color(0.92f, 0.95f, 0.98f);
        }

        private void BuildAimBanner(RectTransform root)
        {
            var rt = CreatePanel("AimBanner", root, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -138f), new Vector2(680f, 36f), new Color(0.16f, 0.12f, 0.04f, 0.92f));
            rt.pivot = new Vector2(0.5f, 1f);
            _aimBanner = rt.gameObject;
            _aimBannerText = CreateText("AimText", rt, new Vector2(12f, -4f), new Vector2(656f, 28f), "", 16, TextAnchor.MiddleCenter);
            _aimBannerText.color = new Color(1.0f, 0.92f, 0.42f);
            _aimBanner.SetActive(false);
        }

        private void BuildBottomLeftUnitCards(RectTransform root)
        {
            var strip = CreatePanel("UnitCardStrip", root, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(14f, 14f), new Vector2(790f, 140f), new Color(0.06f, 0.08f, 0.11f, 0.84f));
            strip.pivot = new Vector2(0f, 0f);

            float cardW = 148f;
            float innerW = cardW - 14f;
            float gap = 8f;

            for (int i = 0; i < MaxUnitCards; i++)
            {
                int idx = i;
                var rt = CreatePanel($"UnitCard_{i}", strip, new Vector2(0f, 0f), new Vector2(0f, 0f),
                    new Vector2(9f + i * (cardW + gap), 10f), new Vector2(cardW, 120f), new Color(0.14f, 0.18f, 0.24f, 0.95f));
                rt.pivot = new Vector2(0f, 0f);

                var btn = rt.gameObject.AddComponent<Button>();
                btn.onClick.AddListener(() => OnUnitCardClicked(idx));

                var c = new UnitCardRefs { Root = rt.gameObject, Bg = rt.GetComponent<Image>() };
                c.HeaderText = CreateText("Header", rt, new Vector2(7f, -5f), new Vector2(96f, 22f), $"[{i + 1}] --", 14, TextAnchor.MiddleLeft);
                c.GroupRowText = CreateText("GrpRow", rt, new Vector2(98f, -5f), new Vector2(44f, 22f), "A·前", 12, TextAnchor.MiddleRight);
                c.GroupRowText.color = new Color(0.55f, 0.84f, 1f);

                // Energy Bar + Shield + Caution Tick
                c.EnergyLabel = CreateText("EnergyLbl", rt, new Vector2(7f, -26f), new Vector2(innerW, 16f), "能量 100%", 11, TextAnchor.MiddleLeft);
                c.EnergyLabel.color = new Color(0.76f, 0.92f, 1f);

                var eBg = CreatePanel("EnergyBg", rt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(7f, -43f), new Vector2(innerW, 14f), new Color(0.06f, 0.08f, 0.10f, 1f));
                eBg.pivot = new Vector2(0f, 1f);
                var eFill = CreatePanel("EnergyFill", eBg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(innerW, 0f), new Color(0.22f, 0.78f, 1f, 1f));
                eFill.pivot = new Vector2(0f, 0.5f);
                c.EnergyFill = eFill.GetComponent<Image>();

                var sFill = CreatePanel("ShieldFill", eBg, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(0f, 4f), new Color(0.82f, 0.98f, 1f, 1f));
                sFill.pivot = new Vector2(0f, 1f);
                c.ShieldFill = sFill.GetComponent<Image>();

                var tick = CreatePanel("CautionTick", eBg, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(45f, 0f), new Vector2(2f, 18f), new Color(1f, 0.88f, 0.12f, 1f));
                c.CautionTick = tick;

                // Emotion Bar (D-006: single-button Inspire when 100%)
                c.EmotionLabel = CreateText("EmoLbl", rt, new Vector2(7f, -61f), new Vector2(innerW, 16f), "情绪 0%", 11, TextAnchor.MiddleLeft);
                c.EmotionLabel.color = new Color(1.0f, 0.78f, 0.36f);

                var mBg = CreatePanel("EmoBg", rt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(7f, -78f), new Vector2(innerW, 11f), new Color(0.06f, 0.06f, 0.08f, 1f));
                mBg.pivot = new Vector2(0f, 1f);
                var mFill = CreatePanel("EmoFill", mBg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(0f, 0f), new Color(1.0f, 0.58f, 0.14f, 1f));
                mFill.pivot = new Vector2(0f, 0.5f);
                c.EmotionFill = mFill.GetComponent<Image>();

                c.StatusText = CreateText("Status", rt, new Vector2(7f, -94f), new Vector2(innerW, 20f), "待命", 12, TextAnchor.MiddleLeft);
                c.StatusText.color = new Color(0.86f, 0.90f, 0.95f);

                _unitCards[i] = c;
            }
        }

        private void BuildBottomCenterCardHand(RectTransform root)
        {
            var tray = CreatePanel("CardHandTray", root, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(818f, 14f), new Vector2(660f, 152f), new Color(0.06f, 0.08f, 0.12f, 0.86f));
            tray.pivot = new Vector2(0f, 0f);

            var title = CreateText("HandTitle", tray, new Vector2(12f, -4f), new Vector2(636f, 18f),
                "战术道具手牌（点击选中或拖入 3D 战场释放 · 瞄准时自动 0.4x 缓速 · 空投随机补牌/Buff）", 12, TextAnchor.MiddleCenter);
            title.color = new Color(0.76f, 0.86f, 0.96f);

            _handEmptyText = CreateText("EmptyHint", tray, new Vector2(20f, -54f), new Vector2(620f, 44f),
                "当前无手牌 — 争夺地图随机空投获取新道具卡或全队增幅", 15, TextAnchor.MiddleCenter);
            _handEmptyText.color = new Color(0.55f, 0.62f, 0.70f);

            float cardW = 152f;
            float gap = 10f;
            for (int i = 0; i < MaxHandSlots; i++)
            {
                int slotIdx = i;
                Vector2 basePos = new Vector2(11f + i * (cardW + gap), 8f);
                var rt = CreatePanel($"HandCard_{i}", tray, new Vector2(0f, 0f), new Vector2(0f, 0f),
                    basePos, new Vector2(cardW, 120f), new Color(0.16f, 0.20f, 0.28f, 0.96f));
                rt.pivot = new Vector2(0f, 0f);

                var btn = rt.gameObject.AddComponent<Button>();
                btn.onClick.AddListener(() =>
                {
                    int id = _handCards[slotIdx].BoundInstanceId;
                    if (id >= 0) _runner?.SelectCard(id);
                });

                var drag = rt.gameObject.AddComponent<CardDragHandler>();
                drag.GetInstanceId = () => _handCards[slotIdx].BoundInstanceId;

                var accent = CreatePanel("Accent", rt, new Vector2(0f, 1f), new Vector2(1f, 1f), Vector2.zero, new Vector2(0f, 6f), Color.cyan);
                accent.pivot = new Vector2(0.5f, 1f);

                var h = new HandCardRefs
                {
                    Root = rt.gameObject,
                    Rect = rt,
                    Bg = rt.GetComponent<Image>(),
                    AccentBar = accent.GetComponent<Image>(),
                    BasePos = basePos
                };
                h.NameText = CreateText("Name", rt, new Vector2(8f, -10f), new Vector2(96f, 24f), "卡牌", 15, TextAnchor.MiddleLeft);
                h.TagText = CreateText("Tag", rt, new Vector2(100f, -10f), new Vector2(44f, 24f), "范围", 11, TextAnchor.MiddleRight);
                h.TagText.color = new Color(1f, 0.88f, 0.45f);
                h.DescText = CreateText("Desc", rt, new Vector2(8f, -38f), new Vector2(136f, 54f), "", 12, TextAnchor.UpperLeft);
                h.DescText.color = new Color(0.84f, 0.90f, 0.95f);
                h.HintText = CreateText("Hint", rt, new Vector2(8f, -96f), new Vector2(136f, 18f), "点击 / 拖拽释放", 11, TextAnchor.MiddleCenter);
                h.HintText.color = new Color(0.60f, 0.82f, 1f);

                rt.gameObject.SetActive(false);
                _handCards[i] = h;
            }
        }

        private void BuildBottomRightControls(RectTransform root)
        {
            var panel = CreatePanel("RightControls", root, new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-14f, 14f), new Vector2(414f, 140f), new Color(0.07f, 0.09f, 0.13f, 0.88f));
            panel.pivot = new Vector2(1f, 0f);

            var pauseBtn = CreateButton("BtnTacPause", panel, new Vector2(10f, -10f), new Vector2(246f, 44f), "⏸ 战术暂停 (Space)", () => _runner?.ToggleTacticalPause());
            _pauseBtnText = pauseBtn.GetComponentInChildren<Text>();
            _pauseBtnText.fontSize = 16;

            _btnRetreat = CreateButton("BtnRetreat", panel, new Vector2(264f, -10f), new Vector2(140f, 44f), "紧急撤退", () => _runner?.TriggerEmergencyRetreat());

            _btnSpeed05 = CreateButton("Btn05x", panel, new Vector2(10f, -62f), new Vector2(94f, 32f), "0.5x", () => _runner?.SetSpeedScale(0.5f));
            _btnSpeed10 = CreateButton("Btn10x", panel, new Vector2(110f, -62f), new Vector2(94f, 32f), "1.0x", () => _runner?.SetSpeedScale(1.0f));
            _btnSpeed15 = CreateButton("Btn15x", panel, new Vector2(210f, -62f), new Vector2(94f, 32f), "1.5x", () => _runner?.SetSpeedScale(1.5f));
            _btnSpeed20 = CreateButton("Btn20x", panel, new Vector2(310f, -62f), new Vector2(94f, 32f), "2.0x", () => _runner?.SetSpeedScale(2.0f));

            _btnTacticalTab = CreateButton("BtnTab", panel, new Vector2(10f, -100f), new Vector2(228f, 30f), "全息战术层 (Tab)", () => _runner?.ObCamera?.ToggleTacticalLayer());
            CreateButton("BtnRestart", panel, new Vector2(246f, -100f), new Vector2(158f, 30f), "重开 / 战前部署", () =>
            {
                if (_summaryPanel != null) _summaryPanel.SetActive(false);
                _runner?.RestartMatch();
            });
        }

        private void BuildPreMatchPanel(RectTransform root)
        {
            var rt = CreatePanel("PreMatchPanel", root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(1560f, 760f), new Color(0.06f, 0.08f, 0.12f, 0.96f));
            _preMatchPanel = rt.gameObject;

            var title = CreateText("PmTitle", rt, new Vector2(28f, -16f), new Vector2(600f, 38f), "战前战术部署 — 5v5 模拟电竞", 26, TextAnchor.MiddleLeft);
            title.color = new Color(1.0f, 0.88f, 0.35f);

            CreateText("SideLbl", rt, new Vector2(1140f, -20f), new Vector2(80f, 30f), "阵营:", 16, TextAnchor.MiddleRight);
            _pmBtnAtk = CreateButton("PmAtk", rt, new Vector2(1230f, -18f), new Vector2(140f, 36f), "进攻方", () => SwitchPreMatchTeam(TeamSide.Attacker));
            _pmBtnDef = CreateButton("PmDef", rt, new Vector2(1382f, -18f), new Vector2(148f, 36f), "防守方", () => SwitchPreMatchTeam(TeamSide.Defender));

            // --- Left Column: Squad, Formation, Group, Marking ---
            var left = CreatePanel("PmLeft", rt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -72f), new Vector2(640f, 600f), new Color(0.09f, 0.12f, 0.17f, 0.95f));
            left.pivot = new Vector2(0f, 1f);
            CreateText("LT", left, new Vector2(16f, -12f), new Vector2(608f, 28f), "1. 阵容 · 阵型布置 · 战术分组 · 对位盯防", 18, TextAnchor.MiddleLeft).color = new Color(0.48f, 0.86f, 1f);

            string[] presetNames = { "均衡 (3+2)", "锋矢 (1-2-2)", "铁桶 (2-2-1)", "口袋 (2-1-2)" };
            for (int i = 0; i < 4; i++)
            {
                int pIdx = i;
                _pmPresetBtns[i] = CreateButton($"Preset_{i}", left, new Vector2(16f + i * 154f, -50f), new Vector2(146f, 34f), presetNames[i], () =>
                {
                    SyncPreMatchDefaultsFromPreset((FormationPreset)pIdx);
                    RefreshPreMatchPanel();
                });
            }

            CreateText("H1", left, new Vector2(16f, -98f), new Vector2(220f, 22f), "机娘（点击切换原型）", 13, TextAnchor.MiddleLeft).color = new Color(0.75f, 0.82f, 0.90f);
            CreateText("H2", left, new Vector2(246f, -98f), new Vector2(92f, 22f), "阵型排位", 13, TextAnchor.MiddleCenter).color = new Color(0.75f, 0.82f, 0.90f);
            CreateText("H3", left, new Vector2(348f, -98f), new Vector2(92f, 22f), "战术分组", 13, TextAnchor.MiddleCenter).color = new Color(0.75f, 0.82f, 0.90f);
            CreateText("H4", left, new Vector2(450f, -98f), new Vector2(174f, 22f), "重点对位盯防", 13, TextAnchor.MiddleCenter).color = new Color(0.75f, 0.82f, 0.90f);

            for (int i = 0; i < 5; i++)
            {
                int r = i;
                float y = -128f - i * 82f;
                var uBtn = CreateButton($"PmUnit_{i}", left, new Vector2(16f, y), new Vector2(220f, 64f), "--", () =>
                {
                    _pmProtoIndices[r] = (_pmProtoIndices[r] + 1) % 5;
                    RefreshPreMatchPanel();
                });
                _pmRowUnitLabels[i] = uBtn.GetComponentInChildren<Text>();

                var pBtn = CreateButton($"PmPos_{i}", left, new Vector2(246f, y), new Vector2(92f, 64f), "前排", () =>
                {
                    _pmRows[r] = (FormationRow)(((int)_pmRows[r] + 1) % 3);
                    RefreshPreMatchPanel();
                });
                _pmRowPosLabels[i] = pBtn.GetComponentInChildren<Text>();

                _pmRowGrpBtns[i] = CreateButton($"PmGrp_{i}", left, new Vector2(348f, y), new Vector2(92f, 64f), "A 主力", () =>
                {
                    _pmGroups[r] = _pmGroups[r] == 0 ? 1 : 0;
                    RefreshPreMatchPanel();
                });

                var mBtn = CreateButton($"PmMark_{i}", left, new Vector2(450f, y), new Vector2(174f, 64f), "无盯防", () =>
                {
                    _pmMarkEnemyIdx[r] = _pmMarkEnemyIdx[r] >= 4 ? -1 : _pmMarkEnemyIdx[r] + 1;
                    RefreshPreMatchPanel();
                });
                _pmRowMarkLabels[i] = mBtn.GetComponentInChildren<Text>();
            }

            CreateText("LNote", left, new Vector2(16f, -546f), new Vector2(608f, 40f),
                "提示：前排优先抢靠前掩体并略降正面伤害；后排优先高台并微增远程命中。\n对位盯防会在目标阵亡、回修或自身低能时自动回落常规任务/撤退。", 12, TextAnchor.MiddleLeft).color = new Color(0.68f, 0.76f, 0.84f);

            // --- Middle Column: Main Tactic, Group Roles, Priority Target ---
            var mid = CreatePanel("PmMid", rt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(684f, -72f), new Vector2(430f, 600f), new Color(0.09f, 0.12f, 0.17f, 0.95f));
            mid.pivot = new Vector2(0f, 1f);
            CreateText("MT", mid, new Vector2(16f, -12f), new Vector2(398f, 28f), "2. 主战术 · 分组职责 · 重点集火", 18, TextAnchor.MiddleLeft).color = new Color(0.48f, 0.86f, 1f);

            string[] tacLabels =
            {
                "常规拉锯\n均衡推进占点与防线换血",
                "诱敌包围\n诱饵前探拉扯 → 伏兵侧翼收口包夹",
                "重点击杀\n全队蓄势同步锁死并斩首重点目标"
            };
            for (int i = 0; i < 3; i++)
            {
                int tIdx = i;
                _pmTacticBtns[i] = CreateButton($"PmTac_{i}", mid, new Vector2(16f, -52f - i * 74f), new Vector2(398f, 64f), tacLabels[i], () =>
                {
                    _pmMainTactic = (MainTactic)tIdx;
                    if (_pmMainTactic == MainTactic.LureAndAmbush)
                    {
                        _pmGroupARole = GroupRole.FlankAmbush;
                        _pmGroupBRole = GroupRole.LureBait;
                    }
                    RefreshPreMatchPanel();
                });
            }

            CreateText("GRLbl", mid, new Vector2(16f, -284f), new Vector2(398f, 22f), "分组职责（点击切换）", 14, TextAnchor.MiddleLeft).color = new Color(0.82f, 0.88f, 0.95f);
            var gaBtn = CreateButton("PmGA", mid, new Vector2(16f, -312f), new Vector2(194f, 48f), "A组: 正面施压", () =>
            {
                _pmGroupARole = (GroupRole)(((int)_pmGroupARole + 1) % 5);
                RefreshPreMatchPanel();
            });
            _pmGroupARoleText = gaBtn.GetComponentInChildren<Text>();

            var gbBtn = CreateButton("PmGB", mid, new Vector2(220f, -312f), new Vector2(194f, 48f), "B组: 侧翼伏击", () =>
            {
                _pmGroupBRole = (GroupRole)(((int)_pmGroupBRole + 1) % 5);
                RefreshPreMatchPanel();
            });
            _pmGroupBRoleText = gbBtn.GetComponentInChildren<Text>();

            CreateText("PTLbl", mid, new Vector2(16f, -378f), new Vector2(398f, 22f), "重点集火目标（局中战术暂停可随时改）", 14, TextAnchor.MiddleLeft).color = new Color(1.0f, 0.65f, 0.65f);
            for (int i = 0; i < 6; i++)
            {
                int enemyIdx = i - 1; // -1 = Auto
                int col = i % 2;
                int row = i / 2;
                _pmPriorityBtns[i] = CreateButton($"PmPrio_{i}", mid, new Vector2(16f + col * 204f, -408f - row * 56f), new Vector2(194f, 46f),
                    enemyIdx < 0 ? "自动选择" : $"敌方 {enemyIdx + 1}", () =>
                    {
                        _pmPriorityEnemyIdx = enemyIdx;
                        RefreshPreMatchPanel();
                    });
            }

            // --- Right Column: Starter Item Cards (pick 1-2) ---
            var right = CreatePanel("PmRight", rt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(1134f, -72f), new Vector2(402f, 600f), new Color(0.09f, 0.12f, 0.17f, 0.95f));
            right.pivot = new Vector2(0f, 1f);
            CreateText("RT", right, new Vector2(16f, -12f), new Vector2(370f, 28f), "3. 开局起手道具卡（自选 1–2 张）", 18, TextAnchor.MiddleLeft).color = new Color(1.0f, 0.84f, 0.32f);
            _pmCardCountText = CreateText("RCount", right, new Vector2(16f, -42f), new Vector2(260f, 22f), "已选 2 / 2 张", 14, TextAnchor.MiddleLeft);
            CreateButton("PmClearCards", right, new Vector2(296f, -40f), new Vector2(90f, 26f), "清空", () =>
            {
                _pmStarterCards.Clear();
                RefreshPreMatchPanel();
            });

            var allCards = TacticalCardCatalog.GetAll();
            for (int i = 0; i < 4; i++)
            {
                var spec = allCards[i];
                var cardType = spec.Type;
                float y = -76f - i * 116f;
                var addBtn = CreateButton($"PmCard_{i}", right, new Vector2(16f, y), new Vector2(316f, 102f), "", () =>
                {
                    if (_pmStarterCards.Count < 2) _pmStarterCards.Add(cardType);
                    else
                    {
                        _pmStarterCards.RemoveAt(0);
                        _pmStarterCards.Add(cardType);
                    }
                    RefreshPreMatchPanel();
                });
                var accent = CreatePanel("Acc", addBtn.transform, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(8f, 0f),
                    new Color(spec.ColorR, spec.ColorG, spec.ColorB, 1f));
                accent.pivot = new Vector2(0f, 0.5f);
                var lbl = addBtn.GetComponentInChildren<Text>();
                lbl.alignment = TextAnchor.MiddleLeft;
                lbl.rectTransform.offsetMin = new Vector2(18f, 6f);
                lbl.rectTransform.offsetMax = new Vector2(-10f, -6f);
                _pmCardPickLabels[i] = lbl;

                _pmCardRemoveBtns[i] = CreateButton($"PmCardRem_{i}", right, new Vector2(338f, y), new Vector2(48f, 102f), "-", () =>
                {
                    _pmStarterCards.Remove(cardType);
                    RefreshPreMatchPanel();
                });
            }

            CreateText("RNote", right, new Vector2(16f, -546f), new Vector2(370f, 40f),
                "局中将随机刷新空投：抢夺后随机发放新道具卡或触发全队即时 Buff（全队过载 / 战区疾行）。", 12, TextAnchor.MiddleLeft).color = new Color(0.72f, 0.80f, 0.88f);

            // Start Match Button
            _pmStartBtn = CreateButton("BtnStartMatch", rt, new Vector2(580f, -688f), new Vector2(400f, 54f), "★ 开始对局", OnConfirmPreMatch);
            _pmStartBtn.GetComponentInChildren<Text>().fontSize = 22;
            SetBtnHighlight(_pmStartBtn, true, new Color(0.18f, 0.72f, 0.42f, 1f));

            _preMatchPanel.SetActive(false);
        }

        private void BuildTacticalPausePanel(RectTransform root)
        {
            var rt = CreatePanel("TacticalPausePanel", root, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(28f, 20f), new Vector2(760f, 590f), new Color(0.06f, 0.08f, 0.13f, 0.94f));
            rt.pivot = new Vector2(0f, 0.5f);
            _pausePanel = rt.gameObject;

            var title = CreateText("TpTitle", rt, new Vector2(20f, -14f), new Vector2(720f, 32f), "⏸ 战术暂停（可自由移动右侧镜头观察 · 修改即时生效）", 20, TextAnchor.MiddleLeft);
            title.color = new Color(1.0f, 0.88f, 0.35f);

            // Main Tactic
            CreateText("TpTacLbl", rt, new Vector2(20f, -54f), new Vector2(200f, 20f), "主战术", 14, TextAnchor.MiddleLeft).color = new Color(0.55f, 0.88f, 1f);
            string[] tacShort = { "常规拉锯", "诱敌包围", "重点击杀" };
            for (int i = 0; i < 3; i++)
            {
                int tIdx = i;
                _tpTacticBtns[i] = CreateButton($"TpTac_{i}", rt, new Vector2(20f + i * 244f, -78f), new Vector2(232f, 40f), tacShort[i], () =>
                {
                    if (_runner?.PlayerCommands == null) return;
                    _runner.PlayerCommands.SetMainTactic((MainTactic)tIdx);
                    ApplyPausePanelNow();
                });
            }

            // Group roles
            var gaBtn = CreateButton("TpGA", rt, new Vector2(20f, -128f), new Vector2(354f, 36f), "A组职责", () =>
            {
                if (_runner?.PlayerCommands == null) return;
                _runner.PlayerCommands.GroupARole = (GroupRole)(((int)_runner.PlayerCommands.GroupARole + 1) % 5);
                ApplyPausePanelNow();
            });
            _tpGroupARoleText = gaBtn.GetComponentInChildren<Text>();

            var gbBtn = CreateButton("TpGB", rt, new Vector2(386f, -128f), new Vector2(354f, 36f), "B组职责", () =>
            {
                if (_runner?.PlayerCommands == null) return;
                _runner.PlayerCommands.GroupBRole = (GroupRole)(((int)_runner.PlayerCommands.GroupBRole + 1) % 5);
                ApplyPausePanelNow();
            });
            _tpGroupBRoleText = gbBtn.GetComponentInChildren<Text>();

            // Priority target
            CreateText("TpPrioLbl", rt, new Vector2(20f, -174f), new Vector2(300f, 20f), "重点集火目标", 14, TextAnchor.MiddleLeft).color = new Color(1.0f, 0.65f, 0.65f);
            for (int i = 0; i < 6; i++)
            {
                int enemyIdx = i - 1;
                _tpPriorityBtns[i] = CreateButton($"TpPrio_{i}", rt, new Vector2(20f + i * 121f, -198f), new Vector2(114f, 42f),
                    enemyIdx < 0 ? "自动" : $"敌{enemyIdx + 1}", () =>
                    {
                        if (_runner == null) return;
                        TeamSide enemyTeam = _runner.PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
                        _runner.PlayerCommands.SetPriorityTarget(_runner.ResolveEnemyUnitIdBySquadIndex(enemyTeam, enemyIdx));
                        ApplyPausePanelNow();
                    });
            }

            // 5 Squad rows
            CreateText("TpRowLbl", rt, new Vector2(20f, -252f), new Vector2(720f, 20f), "单兵排位 / 分组 / 对位盯防（点击切换）", 14, TextAnchor.MiddleLeft).color = new Color(0.80f, 0.88f, 0.96f);
            for (int i = 0; i < 5; i++)
            {
                int r = i;
                float y = -278f - i * 48f;
                _tpRowUnitLabels[i] = CreateText($"TpU_{i}", rt, new Vector2(20f, y), new Vector2(210f, 40f), "--", 15, TextAnchor.MiddleLeft);

                var pBtn = CreateButton($"TpP_{i}", rt, new Vector2(240f, y), new Vector2(110f, 40f), "前排", () =>
                {
                    var u = _runner?.GetPlayerUnitBySquadIndex(r);
                    if (u == null) return;
                    u.FormationRow = (FormationRow)(((int)u.FormationRow + 1) % 3);
                    ApplyPausePanelNow();
                });
                _tpRowPosLabels[i] = pBtn.GetComponentInChildren<Text>();

                _tpRowGrpBtns[i] = CreateButton($"TpG_{i}", rt, new Vector2(360f, y), new Vector2(110f, 40f), "A 主力", () =>
                {
                    var u = _runner?.GetPlayerUnitBySquadIndex(r);
                    if (u == null) return;
                    u.TacticalGroupId = u.TacticalGroupId == 0 ? 1 : 0;
                    ApplyPausePanelNow();
                });

                var mBtn = CreateButton($"TpM_{i}", rt, new Vector2(480f, y), new Vector2(260f, 40f), "盯防: 无", () =>
                {
                    if (_runner == null) return;
                    TeamSide enemyTeam = _runner.PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
                    int curId = _runner.PlayerCommands.GetMarkingTarget(r);
                    int curIdx = _runner.FindSquadIndexByUnitId(enemyTeam, curId);
                    int nextIdx = curIdx >= 4 ? -1 : curIdx + 1;
                    _runner.PlayerCommands.SetMarkingTarget(r, _runner.ResolveEnemyUnitIdBySquadIndex(enemyTeam, nextIdx));
                    ApplyPausePanelNow();
                });
                _tpRowMarkLabels[i] = mBtn.GetComponentInChildren<Text>();
            }

            var resumeBtn = CreateButton("TpResume", rt, new Vector2(20f, -530f), new Vector2(470f, 44f), "▶ 继续战斗 (Space)", () => _runner?.ToggleTacticalPause());
            resumeBtn.GetComponentInChildren<Text>().fontSize = 18;
            SetBtnHighlight(resumeBtn, true, new Color(0.18f, 0.68f, 0.42f, 1f));

            var retBtn = CreateButton("TpRetreat", rt, new Vector2(506f, -530f), new Vector2(234f, 44f), "切换全军紧急撤退", () => _runner?.TriggerEmergencyRetreat());
            SetBtnHighlight(retBtn, true, new Color(0.76f, 0.28f, 0.24f, 1f));

            _pausePanel.SetActive(false);
        }

        private void BuildSummaryOverlay(RectTransform root)
        {
            var rt = CreatePanel("MatchSummaryOverlay", root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(820f, 520f), new Color(0.06f, 0.08f, 0.12f, 0.95f));
            _summaryPanel = rt.gameObject;

            _summaryTitle = CreateText("SummaryTitle", rt, new Vector2(24f, -18f), new Vector2(772f, 36f), "赛后复盘", 24, TextAnchor.MiddleCenter);
            _summaryTitle.color = new Color(1f, 0.86f, 0.25f);

            _summaryBody = CreateText("SummaryBody", rt, new Vector2(28f, -66f), new Vector2(764f, 376f), "", 15, TextAnchor.UpperLeft);

            CreateButton("BtnPlayAgain", rt, new Vector2(310f, -458f), new Vector2(200f, 42f), "下一局 / 战前部署", () =>
            {
                _summaryPanel.SetActive(false);
                _runner?.RestartMatch();
            });

            _summaryPanel.SetActive(false);
        }

        private void OnUnitCardClicked(int squadIndex)
        {
            if (_runner == null || _runner.World == null) return;
            var u = _runner.GetPlayerUnitBySquadIndex(squadIndex);
            if (u == null) return;

            // Convenient shortcut: if aiming EnergyBattery, clicking a unit card casts it straight on her
            if (_runner.IsAimingCard && _runner.SelectedCardType == TacticalCardType.EnergyBattery)
            {
                if (u.IsAlive)
                {
                    _runner.TryPlaySelectedCardOnUnit(u.UnitId);
                }
                return;
            }

            _runner.InspirePlayerUnit(squadIndex);
        }

        private void SwitchPreMatchTeam(TeamSide newTeam)
        {
            if (_pmTeam == newTeam) return;
            _pmTeam = newTeam;
            _pmPriorityEnemyIdx = -1;
            for (int i = 0; i < 5; i++) _pmMarkEnemyIdx[i] = -1;
            _runner?.PreviewPreMatch(_pmTeam, BuildPreMatchSquadSpecs());
            RefreshPreMatchPanel();
        }

        private void SyncPreMatchDefaultsFromPreset(FormationPreset preset)
        {
            _pmFormation = preset;
            var protos = PrototypeRosterFactory.GetAllPrototypes();
            for (int i = 0; i < 5; i++)
            {
                var dir = protos[_pmProtoIndices[i]].Direction;
                switch (preset)
                {
                    case FormationPreset.Spearhead:
                        _pmRows[i] = dir == DesignDirection.Assault ? FormationRow.Front
                            : (dir == DesignDirection.Bastion || dir == DesignDirection.Skirmisher) ? FormationRow.Mid : FormationRow.Back;
                        _pmGroups[i] = (dir == DesignDirection.Skirmisher || dir == DesignDirection.Assault) ? 1 : 0;
                        break;
                    case FormationPreset.BastionWall:
                        _pmRows[i] = (dir == DesignDirection.Bastion || dir == DesignDirection.Assault) ? FormationRow.Front
                            : dir == DesignDirection.Commander ? FormationRow.Mid : FormationRow.Back;
                        _pmGroups[i] = dir == DesignDirection.Skirmisher ? 1 : 0;
                        break;
                    case FormationPreset.CrescentPocket:
                        _pmRows[i] = (dir == DesignDirection.Skirmisher || dir == DesignDirection.Bastion) ? FormationRow.Front
                            : dir == DesignDirection.Assault ? FormationRow.Mid : FormationRow.Back;
                        _pmGroups[i] = dir == DesignDirection.Skirmisher ? 1 : 0;
                        break;
                    default:
                        _pmRows[i] = (dir == DesignDirection.Bastion || dir == DesignDirection.Assault) ? FormationRow.Front
                            : dir == DesignDirection.Commander ? FormationRow.Mid : FormationRow.Back;
                        _pmGroups[i] = (dir == DesignDirection.Skirmisher || dir == DesignDirection.Support) ? 1 : 0;
                        break;
                }
            }
        }

        private UnitSpec[] BuildPreMatchSquadSpecs()
        {
            var specs = new UnitSpec[5];
            for (int i = 0; i < 5; i++)
            {
                specs[i] = CreateProtoByIndex(_pmProtoIndices[i]);
            }
            return specs;
        }

        private static UnitSpec CreateProtoByIndex(int idx)
        {
            switch (idx % 5)
            {
                case 0: return PrototypeRosterFactory.CreateAssault();
                case 1: return PrototypeRosterFactory.CreateSkirmisher();
                case 2: return PrototypeRosterFactory.CreateBastion();
                case 3: return PrototypeRosterFactory.CreateSupport();
                default: return PrototypeRosterFactory.CreateCommander();
            }
        }

        private void OnConfirmPreMatch()
        {
            if (_runner == null || _pmStarterCards.Count < 1) return;
            _runner.ConfirmPreMatchAndStart(
                _pmTeam,
                BuildPreMatchSquadSpecs(),
                _pmMainTactic,
                _pmFormation,
                _pmGroupARole,
                _pmGroupBRole,
                _pmPriorityEnemyIdx,
                _pmMarkEnemyIdx,
                _pmRows,
                _pmGroups,
                new List<TacticalCardType>(_pmStarterCards));
        }

        private void ApplyPausePanelNow()
        {
            if (_runner == null || _runner.World == null) return;
            var cmd = _runner.PlayerCommands;
            TeamSide enemyTeam = _runner.PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
            var rows = new FormationRow[5];
            var groups = new int[5];
            var marks = new int[5];
            for (int i = 0; i < 5; i++)
            {
                var u = _runner.GetPlayerUnitBySquadIndex(i);
                rows[i] = u != null ? u.FormationRow : FormationRow.Mid;
                groups[i] = u != null ? u.TacticalGroupId : 0;
                marks[i] = _runner.FindSquadIndexByUnitId(enemyTeam, cmd.GetMarkingTarget(i));
            }
            int prioIdx = _runner.FindSquadIndexByUnitId(enemyTeam, cmd.PriorityTargetUnitId);
            _runner.ApplyLiveTactics(cmd.MainTactic, cmd.GroupARole, cmd.GroupBRole, prioIdx, marks, rows, groups);
            RefreshTacticalPausePanel();
        }

        private void Update()
        {
            if (_runner == null || _runner.World == null) return;

            for (int i = 0; i < MaxHandSlots; i++)
            {
                var drag = _handCards[i].Root.GetComponent<CardDragHandler>();
                if (drag != null && drag.Runner == null) drag.Runner = _runner;
            }

            bool showPreMatch = _runner.IsPreMatchOpen;
            if (_preMatchPanel.activeSelf != showPreMatch)
            {
                _preMatchPanel.SetActive(showPreMatch);
            }
            if (showPreMatch && !_wasPreMatchVisible)
            {
                _pmTeam = _runner.PlayerTeam;
                RefreshPreMatchPanel();
            }
            _wasPreMatchVisible = showPreMatch;

            bool showPause = _runner.IsTacticalPauseOpen && !showPreMatch;
            if (_pausePanel.activeSelf != showPause)
            {
                _pausePanel.SetActive(showPause);
            }
            if (showPause && !_wasPauseVisible)
            {
                RefreshTacticalPausePanel();
            }
            _wasPauseVisible = showPause;

            HandleHotkeys();
            RefreshTopBar();
            RefreshAimBanner();
            RefreshUnitCards();
            RefreshCardHand();
            RefreshRightControls();
            RefreshFeedAndSummary();
        }

        private void HandleHotkeys()
        {
            var kb = Keyboard.current;
            if (kb == null || _runner.IsPreMatchOpen) return;

            if (kb.escapeKey.wasPressedThisFrame)
            {
                if (_runner.IsAimingCard) _runner.CancelCardSelection();
                else if (_runner.IsTacticalPauseOpen) _runner.ToggleTacticalPause();
                return;
            }

            if (_runner.IsTacticalPauseOpen) return;

            if (kb.digit1Key.wasPressedThisFrame) OnUnitCardClicked(0);
            else if (kb.digit2Key.wasPressedThisFrame) OnUnitCardClicked(1);
            else if (kb.digit3Key.wasPressedThisFrame) OnUnitCardClicked(2);
            else if (kb.digit4Key.wasPressedThisFrame) OnUnitCardClicked(3);
            else if (kb.digit5Key.wasPressedThisFrame) OnUnitCardClicked(4);
        }

        private void RefreshTopBar()
        {
            var w = _runner.World;
            var cmd = _runner.PlayerCommands;

            _pointAText.text = $"据点 A ({OwnerLabel(w.PointA.Owner)}) {w.PointA.AttackerProgress:F0}%";
            _pointBText.text = $"据点 B ({OwnerLabel(w.PointB.Owner)}) {w.PointB.AttackerProgress:F0}%";
            _barAFill.rectTransform.sizeDelta = new Vector2(220f * (w.PointA.AttackerProgress / 100f), 0f);
            _barBFill.rectTransform.sizeDelta = new Vector2(220f * (w.PointB.AttackerProgress / 100f), 0f);

            string sideTag = _runner.PlayerTeam == TeamSide.Attacker ? " [你:攻方]" : " [你:守方]";
            _ticketsText.text = $"进攻兵力: {w.AttackerTickets}/{w.Config.AttackerStartingTickets}{sideTag}";
            float remain = Mathf.Max(0f, w.Config.MatchDurationSeconds - w.MatchTime);
            _clockText.text = $"剩余 {Mathf.FloorToInt(remain / 60f):D2}:{Mathf.FloorToInt(remain % 60f):D2}"
                + (w.RecommendFastForward ? "  [敌方团灭·可提速]" : "");

            SetBtnHighlight(_btnFocusA, !cmd.AirdropPriorityActive && cmd.Focus == StrategicFocus.FocusA);
            SetBtnHighlight(_btnSplit, !cmd.AirdropPriorityActive && cmd.Focus == StrategicFocus.SplitPush);
            SetBtnHighlight(_btnFocusB, !cmd.AirdropPriorityActive && cmd.Focus == StrategicFocus.FocusB);

            bool showDrop = w.Airdrop.State.IsWarningOrAvailable;
            if (_btnAirdropPriority.gameObject.activeSelf != showDrop) _btnAirdropPriority.gameObject.SetActive(showDrop);
            if (showDrop)
            {
                string reward = w.Airdrop.State.GetRewardDisplayName();
                string phaseTxt = w.Airdrop.State.Phase == AirdropPhase.Warning
                    ? $"空投 {w.Airdrop.State.CountdownTimer:F0}s · {reward}"
                    : $"已落地 {w.Airdrop.State.CountdownTimer:F0}s · {reward}";
                _airdropBtnText.text = (cmd.AirdropPriorityActive ? "★[已选] " : "★ ") + phaseTxt;
                Color dropCol = w.Airdrop.State.IsBuffDrop ? new Color(0.18f, 0.72f, 0.44f, 1f) : new Color(0.88f, 0.66f, 0.12f, 1f);
                SetBtnHighlight(_btnAirdropPriority, cmd.AirdropPriorityActive, dropCol);
            }

            string prioName = "自动";
            if (cmd.PriorityTargetUnitId >= 0)
            {
                var pu = w.GetUnit(cmd.PriorityTargetUnitId);
                if (pu != null) prioName = pu.Spec.DisplayName;
            }
            _playbookStripText.text = $"主战术: {cmd.PlaybookStatusLabel}  |  重点集火: {prioName}";

            var sb = new StringBuilder(64);
            if (cmd.HasTeamOverload) sb.Append($"⚡全队过载 {cmd.TeamOverloadTimer:F1}s  ");
            if (cmd.HasTeamHaste) sb.Append($"»战区疾行 {cmd.TeamHasteTimer:F1}s");
            _buffStripText.text = sb.ToString();
        }

        private void RefreshAimBanner()
        {
            bool aiming = _runner.IsAimingCard && !_runner.IsPreMatchOpen;
            if (_aimBanner.activeSelf != aiming) _aimBanner.SetActive(aiming);
            if (aiming)
            {
                _aimBannerText.text = _runner.CardAimHint + "  [0.4x 缓速]";
            }
        }

        private void RefreshUnitCards()
        {
            var cmd = _runner.PlayerCommands;
            const float barW = 134f;
            float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 8f);

            for (int i = 0; i < MaxUnitCards; i++)
            {
                var u = _runner.GetPlayerUnitBySquadIndex(i);
                var c = _unitCards[i];
                if (u == null)
                {
                    c.Root.SetActive(false);
                    continue;
                }
                if (!c.Root.activeSelf) c.Root.SetActive(true);

                c.HeaderText.text = $"[{i + 1}] {u.Spec.DisplayName}";
                string grp = u.TacticalGroupId == 0 ? "A" : "B";
                c.GroupRowText.text = $"{grp}·{RowShort(u.FormationRow)}";
                c.GroupRowText.color = u.TacticalGroupId == 0 ? new Color(0.50f, 0.85f, 1f) : new Color(1.0f, 0.78f, 0.35f);

                // Card background highlights strongly when Emotion is full or Inspired!
                if (!u.IsAlive)
                {
                    c.Bg.color = new Color(0.11f, 0.11f, 0.14f, 0.82f);
                }
                else if (u.IsInspired)
                {
                    c.Bg.color = Color.Lerp(new Color(0.42f, 0.32f, 0.08f, 0.96f), new Color(0.58f, 0.45f, 0.10f, 0.98f), pulse);
                }
                else if (u.IsEmotionFull)
                {
                    c.Bg.color = Color.Lerp(new Color(0.32f, 0.22f, 0.06f, 0.96f), new Color(0.62f, 0.42f, 0.08f, 0.98f), pulse);
                }
                else
                {
                    c.Bg.color = new Color(0.14f, 0.18f, 0.24f, 0.95f);
                }

                // Energy & Shield
                if (u.IsAlive)
                {
                    string sh = u.Shield > 0.5f ? $" (+{u.Shield:F0}盾)" : "";
                    c.EnergyLabel.text = $"能量 {u.EnergyPercent:F0}%{sh}";
                    float ePct = Mathf.Clamp01(u.EnergyPercent / 100f);
                    c.EnergyFill.rectTransform.sizeDelta = new Vector2(barW * ePct, 0f);
                    c.EnergyFill.color = u.IsBelowCaution ? new Color(1.0f, 0.60f, 0.16f, 1f) : new Color(0.22f, 0.78f, 1f, 1f);
                    c.ShieldFill.rectTransform.sizeDelta = new Vector2(barW * Mathf.Clamp01(u.Shield / 40f), 4f);
                    c.CautionTick.anchoredPosition = new Vector2(barW * Mathf.Clamp01(u.EffectiveCautionThreshold / 100f), 0f);
                }
                else
                {
                    c.EnergyLabel.text = $"复活 {u.RespawnTimer:F1}s";
                    c.EnergyFill.rectTransform.sizeDelta = Vector2.zero;
                    c.ShieldFill.rectTransform.sizeDelta = Vector2.zero;
                }

                // Emotion bar
                float mPct = u.IsInspired ? 1f : Mathf.Clamp01(u.Emotion / 100f);
                c.EmotionFill.rectTransform.sizeDelta = new Vector2(barW * mPct, 0f);
                if (!u.IsAlive)
                {
                    c.EmotionLabel.text = "情绪 0%";
                    c.EmotionFill.color = new Color(0.35f, 0.35f, 0.35f, 1f);
                }
                else if (u.IsInspired)
                {
                    c.EmotionLabel.text = $"⚡ 高燃 {u.InspiredTimer:F1}s";
                    c.EmotionLabel.color = new Color(1.0f, 0.98f, 0.55f);
                    c.EmotionFill.color = new Color(1.0f, 0.96f, 0.35f, 1f);
                }
                else if (u.IsEmotionFull)
                {
                    c.EmotionLabel.text = $"★ 满! 点/[{i + 1}]激励";
                    c.EmotionLabel.color = new Color(1.0f, 0.96f, 0.40f);
                    c.EmotionFill.color = Color.Lerp(new Color(1.0f, 0.72f, 0.12f, 1f), new Color(1.0f, 1.0f, 0.72f, 1f), pulse);
                }
                else
                {
                    c.EmotionLabel.text = $"情绪 {u.Emotion:F0}%";
                    c.EmotionLabel.color = new Color(1.0f, 0.78f, 0.36f);
                    c.EmotionFill.color = new Color(1.0f, 0.56f, 0.14f, 1f);
                }

                // Status / Playbook role / Marking
                if (!u.IsAlive)
                {
                    c.StatusText.text = "弹射出局";
                }
                else
                {
                    string rolePrefix = PlaybookRolePrefix(u.ActivePlaybookRole);
                    int markedId = cmd.GetMarkingTarget(u.SquadIndex);
                    if (string.IsNullOrEmpty(rolePrefix) && markedId >= 0)
                    {
                        var me = _runner.World.GetUnit(markedId);
                        if (me != null) rolePrefix = $"[盯{me.Spec.DisplayName}] ";
                    }
                    c.StatusText.text = rolePrefix + u.CurrentActionLabel;
                }
            }
        }

        private void RefreshCardHand()
        {
            var hand = _runner.PlayerCommands.CardHand;
            _handEmptyText.gameObject.SetActive(hand.Count == 0);

            for (int i = 0; i < MaxHandSlots; i++)
            {
                var h = _handCards[i];
                if (i >= hand.Count)
                {
                    h.BoundInstanceId = -1;
                    if (h.Root.activeSelf) h.Root.SetActive(false);
                    continue;
                }

                var inst = hand[i];
                var spec = TacticalCardCatalog.Get(inst.Type);
                if (spec == null)
                {
                    h.Root.SetActive(false);
                    continue;
                }

                if (!h.Root.activeSelf) h.Root.SetActive(true);
                h.BoundInstanceId = inst.InstanceId;
                h.NameText.text = spec.Name;
                h.TagText.text = spec.ShortTag;
                h.DescText.text = spec.Description;
                h.AccentBar.color = new Color(spec.ColorR, spec.ColorG, spec.ColorB, 1f);

                bool selected = _runner.SelectedCardInstanceId == inst.InstanceId;
                h.Bg.color = selected
                    ? new Color(0.28f, 0.36f, 0.48f, 0.99f)
                    : new Color(0.16f, 0.20f, 0.28f, 0.95f);
                h.Rect.anchoredPosition = selected ? (h.BasePos + new Vector2(0f, 18f)) : h.BasePos;
                h.HintText.text = selected ? "★ 已选中 · 点击地图" : "点击 / 拖拽释放";
                h.HintText.color = selected ? new Color(1.0f, 0.92f, 0.35f) : new Color(0.60f, 0.82f, 1f);
            }
        }

        private void RefreshRightControls()
        {
            var cmd = _runner.PlayerCommands;
            _pauseBtnText.text = _runner.IsTacticalPauseOpen ? "▶ 继续战斗 (Space)" : "⏸ 战术暂停 (Space)";

            bool retreating = cmd.Tempo == TempoLevel.EmergencyRetreat;
            _btnRetreat.GetComponentInChildren<Text>().text = retreating ? "取消撤退" : "紧急撤退";
            SetBtnHighlight(_btnRetreat, retreating, new Color(0.18f, 0.68f, 0.42f, 1f));

            bool running = !_runner.IsPaused && !_runner.IsTacticalPauseOpen && !_runner.IsPreMatchOpen;
            SetBtnHighlight(_btnSpeed05, running && Mathf.Approximately(_runner.SimSpeedScale, 0.5f));
            SetBtnHighlight(_btnSpeed10, running && Mathf.Approximately(_runner.SimSpeedScale, 1.0f));
            SetBtnHighlight(_btnSpeed15, running && Mathf.Approximately(_runner.SimSpeedScale, 1.5f));
            SetBtnHighlight(_btnSpeed20, running && Mathf.Approximately(_runner.SimSpeedScale, 2.0f));
            SetBtnHighlight(_btnTacticalTab, _runner.ObCamera != null && _runner.ObCamera.IsTacticalMode);
        }

        private void RefreshPreMatchPanel()
        {
            if (_runner == null || _runner.World == null) return;
            SetBtnHighlight(_pmBtnAtk, _pmTeam == TeamSide.Attacker, new Color(0.18f, 0.56f, 0.92f, 1f));
            SetBtnHighlight(_pmBtnDef, _pmTeam == TeamSide.Defender, new Color(0.86f, 0.30f, 0.30f, 1f));

            for (int i = 0; i < 4; i++) SetBtnHighlight(_pmPresetBtns[i], (int)_pmFormation == i);
            for (int i = 0; i < 3; i++) SetBtnHighlight(_pmTacticBtns[i], (int)_pmMainTactic == i, new Color(0.24f, 0.56f, 0.88f, 1f));

            TeamSide enemyTeam = _pmTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;
            var protos = PrototypeRosterFactory.GetAllPrototypes();
            for (int i = 0; i < 5; i++)
            {
                var sp = protos[_pmProtoIndices[i]];
                _pmRowUnitLabels[i].text = $"[{i + 1}] {sp.DisplayName} ({DirLabel(sp.Direction)})\n性格: {PersonalityLabel(sp.DefaultPersonality)}";
                _pmRowPosLabels[i].text = RowLabel(_pmRows[i]);
                _pmRowGrpBtns[i].GetComponentInChildren<Text>().text = _pmGroups[i] == 0 ? "A 主力" : "B 机动";
                SetBtnHighlight(_pmRowGrpBtns[i], true, _pmGroups[i] == 0 ? new Color(0.18f, 0.44f, 0.72f, 1f) : new Color(0.68f, 0.44f, 0.14f, 1f));

                int mIdx = _pmMarkEnemyIdx[i];
                if (mIdx < 0) _pmRowMarkLabels[i].text = "无盯防";
                else
                {
                    var eu = _runner.GetUnitByTeamAndSquadIndex(enemyTeam, mIdx);
                    _pmRowMarkLabels[i].text = eu != null ? $"盯防: {eu.Spec.DisplayName}" : $"盯防: 敌{mIdx + 1}";
                }
            }

            _pmGroupARoleText.text = $"A组(主力)\n{GroupRoleLabel(_pmGroupARole)}";
            _pmGroupBRoleText.text = $"B组(机动)\n{GroupRoleLabel(_pmGroupBRole)}";

            for (int i = 0; i < 6; i++)
            {
                int eIdx = i - 1;
                if (eIdx < 0) _pmPriorityBtns[i].GetComponentInChildren<Text>().text = "自动选择";
                else
                {
                    var eu = _runner.GetUnitByTeamAndSquadIndex(enemyTeam, eIdx);
                    _pmPriorityBtns[i].GetComponentInChildren<Text>().text = eu != null
                        ? $"{eu.Spec.DisplayName} ({DirLabel(eu.Spec.Direction)})"
                        : $"敌方 {eIdx + 1}";
                }
                SetBtnHighlight(_pmPriorityBtns[i], _pmPriorityEnemyIdx == eIdx, new Color(0.80f, 0.24f, 0.24f, 1f));
            }

            _pmCardCountText.text = $"已选 {_pmStarterCards.Count} / 2 张（至少选 1 张）";
            var allCards = TacticalCardCatalog.GetAll();
            for (int i = 0; i < 4; i++)
            {
                var spec = allCards[i];
                int count = 0;
                for (int k = 0; k < _pmStarterCards.Count; k++)
                {
                    if (_pmStarterCards[k] == spec.Type) count++;
                }
                string badge = count > 0 ? $"  ★已选 ×{count}" : "  (点击加入)";
                _pmCardPickLabels[i].text = $"{spec.Name} [{spec.ShortTag}]{badge}\n{spec.Description}";
                _pmCardRemoveBtns[i].interactable = count > 0;
            }

            _pmStartBtn.interactable = _pmStarterCards.Count >= 1;
            SetBtnHighlight(_pmStartBtn, _pmStarterCards.Count >= 1, new Color(0.18f, 0.72f, 0.42f, 1f));
        }

        private void RefreshTacticalPausePanel()
        {
            if (_runner == null || _runner.World == null) return;
            var cmd = _runner.PlayerCommands;
            TeamSide enemyTeam = _runner.PlayerTeam == TeamSide.Attacker ? TeamSide.Defender : TeamSide.Attacker;

            for (int i = 0; i < 3; i++) SetBtnHighlight(_tpTacticBtns[i], (int)cmd.MainTactic == i);
            _tpGroupARoleText.text = $"A组(主力)职责：{GroupRoleLabel(cmd.GroupARole)}";
            _tpGroupBRoleText.text = $"B组(机动)职责：{GroupRoleLabel(cmd.GroupBRole)}";

            int curPrioIdx = _runner.FindSquadIndexByUnitId(enemyTeam, cmd.PriorityTargetUnitId);
            for (int i = 0; i < 6; i++)
            {
                int eIdx = i - 1;
                if (eIdx < 0) _tpPriorityBtns[i].GetComponentInChildren<Text>().text = "自动";
                else
                {
                    var eu = _runner.GetUnitByTeamAndSquadIndex(enemyTeam, eIdx);
                    string st = eu == null ? "" : (eu.IsAlive ? $"{eu.EnergyPercent:F0}%" : "阵亡");
                    _tpPriorityBtns[i].GetComponentInChildren<Text>().text = eu != null ? $"{eu.Spec.DisplayName}\n{st}" : $"敌{eIdx + 1}";
                }
                SetBtnHighlight(_tpPriorityBtns[i], curPrioIdx == eIdx, new Color(0.80f, 0.24f, 0.24f, 1f));
            }

            for (int i = 0; i < 5; i++)
            {
                var u = _runner.GetPlayerUnitBySquadIndex(i);
                if (u == null) continue;
                string st = u.IsAlive ? $"{u.EnergyPercent:F0}% | 情{u.Emotion:F0}%" : $"复活{u.RespawnTimer:F1}s";
                _tpRowUnitLabels[i].text = $"[{i + 1}] {u.Spec.DisplayName} ({st})";
                _tpRowPosLabels[i].text = RowLabel(u.FormationRow);
                _tpRowGrpBtns[i].GetComponentInChildren<Text>().text = u.TacticalGroupId == 0 ? "A 主力" : "B 机动";
                SetBtnHighlight(_tpRowGrpBtns[i], true, u.TacticalGroupId == 0 ? new Color(0.18f, 0.44f, 0.72f, 1f) : new Color(0.68f, 0.44f, 0.14f, 1f));

                int mId = cmd.GetMarkingTarget(i);
                var me = mId >= 0 ? _runner.World.GetUnit(mId) : null;
                _tpRowMarkLabels[i].text = me != null ? $"盯防: {me.Spec.DisplayName}" : "盯防: 无";
            }
        }

        private void RefreshFeedAndSummary()
        {
            var feed = _runner.RecentEventLog;
            var sb = new StringBuilder(256);
            for (int i = 0; i < feed.Count; i++) sb.AppendLine(feed[i]);
            _feedText.text = sb.ToString();

            var w = _runner.World;
            if (w.IsMatchOver && !_summaryPanel.activeSelf)
            {
                _summaryPanel.SetActive(true);
                _summaryTitle.text = w.Winner == _runner.PlayerTeam ? "胜利！战区复盘" : "战败 — 战区复盘";
                var sum = new StringBuilder(512);
                sum.AppendLine(w.EndReason);
                sum.AppendLine($"用时: {w.MatchTime:F1}s | 剩余进攻兵力: {w.AttackerTickets}/{w.Config.AttackerStartingTickets}");
                sum.AppendLine();
                sum.AppendLine("阵营  机娘          有效输出   击坠/出局   空投   激励   保票撤退   占点");
                sum.AppendLine("--------------------------------------------------------------------------");
                for (int i = 0; i < w.Units.Count; i++)
                {
                    var u = w.Units[i];
                    string side = u.Team == TeamSide.Attacker ? "攻方" : "守方";
                    sum.AppendLine($"{side}  {u.Spec.DisplayName,-8}   {u.Stats.EffectiveDamageDealt,7:F0}     {u.Stats.EjectionsCaused}/{u.Stats.TimesEjected,-6}   {u.Stats.AirdropsSecured,-4}   {u.Stats.TimesInspired,-4}   {u.Stats.SuccessfulRetreats,-6}   {u.Stats.CaptureSeconds:F1}s");
                }
                _summaryBody.text = sum.ToString();
            }
        }

        private void OnGUI()
        {
            if (_runner == null || _runner.World == null || _runner.IsPreMatchOpen) return;
            Camera cam = Camera.main;
            if (cam == null) return;

            if (_bubbleStyle == null)
            {
                _bubbleStyle = new GUIStyle(GUI.skin.box)
                {
                    font = _font,
                    fontSize = 13,
                    alignment = TextAnchor.MiddleCenter,
                    normal = { textColor = new Color(1f, 0.96f, 0.65f) }
                };
                _nameTagStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font,
                    fontSize = 12,
                    alignment = TextAnchor.MiddleCenter,
                    normal = { textColor = Color.white }
                };
            }

            int priorityId = _runner.PlayerCommands != null ? _runner.PlayerCommands.PriorityTargetUnitId : -1;
            for (int i = 0; i < _runner.World.Units.Count; i++)
            {
                var u = _runner.World.Units[i];
                if (!u.IsAlive) continue;
                if (!_runner.UnitViews.TryGetValue(u.UnitId, out var view)) continue;

                Vector3 screen = cam.WorldToScreenPoint(view.OverheadWorldPos);
                if (screen.z <= 0f) continue;

                float guiX = screen.x;
                float guiY = Screen.height - screen.y;

                string tag = u.Spec.DisplayName;
                if (u.Team == _runner.PlayerTeam && u.ActivePlaybookRole != PlaybookRole.None)
                {
                    tag = PlaybookRolePrefix(u.ActivePlaybookRole) + tag;
                }
                else if (u.Team != _runner.PlayerTeam && u.UnitId == priorityId)
                {
                    tag = "★重点 " + tag;
                }

                _nameTagStyle.normal.textColor = (u.Team != _runner.PlayerTeam && u.UnitId == priorityId)
                    ? new Color(1.0f, 0.30f, 0.25f)
                    : u.IsInspired
                        ? new Color(1.0f, 0.96f, 0.42f)
                        : u.Team == TeamSide.Attacker
                            ? new Color(0.75f, 0.93f, 1f)
                            : new Color(1f, 0.74f, 0.74f);
                GUI.Label(new Rect(guiX - 75f, guiY - 22f, 150f, 20f), tag, _nameTagStyle);

                if (!string.IsNullOrEmpty(view.ActiveBubbleText) && Time.unscaledTime < view.BubbleExpireTime)
                {
                    GUI.Box(new Rect(guiX - 96f, guiY - 48f, 192f, 24f), view.ActiveBubbleText, _bubbleStyle);
                }
            }
        }

        // --- UI Factory & Label Helpers ---

        private static RectTransform CreatePanel(string name, Transform parent, Vector2 anchorMin, Vector2 anchorMax, Vector2 anchoredPos, Vector2 size, Color color)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            var img = go.AddComponent<Image>();
            img.color = color;
            return rt;
        }

        private Text CreateText(string name, Transform parent, Vector2 topLeftPos, Vector2 size, string content, int fontSize, TextAnchor align)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rt = go.AddComponent<RectTransform>();
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = topLeftPos;
            rt.sizeDelta = size;
            var txt = go.AddComponent<Text>();
            txt.font = _font;
            txt.fontSize = fontSize;
            txt.alignment = align;
            txt.color = Color.white;
            txt.text = content;
            txt.raycastTarget = false;
            return txt;
        }

        private Button CreateButton(string name, Transform parent, Vector2 topLeftPos, Vector2 size, string label, UnityEngine.Events.UnityAction onClick)
        {
            var rt = CreatePanel(name, parent, new Vector2(0f, 1f), new Vector2(0f, 1f), topLeftPos, size, new Color(0.18f, 0.23f, 0.30f, 0.95f));
            rt.pivot = new Vector2(0f, 1f);
            var btn = rt.gameObject.AddComponent<Button>();
            btn.onClick.AddListener(onClick);

            var txt = CreateText("Label", rt, Vector2.zero, size, label, 14, TextAnchor.MiddleCenter);
            txt.rectTransform.anchorMin = Vector2.zero;
            txt.rectTransform.anchorMax = Vector2.one;
            txt.rectTransform.offsetMin = Vector2.zero;
            txt.rectTransform.offsetMax = Vector2.zero;
            return btn;
        }

        private static void SetBtnHighlight(Button btn, bool active, Color? activeColor = null)
        {
            if (btn == null) return;
            var img = btn.GetComponent<Image>();
            if (img == null) return;
            img.color = active
                ? (activeColor ?? new Color(0.20f, 0.56f, 0.90f, 1f))
                : new Color(0.18f, 0.22f, 0.29f, 0.94f);
        }

        private static string OwnerLabel(TeamSide side) => side == TeamSide.Attacker ? "攻方" : "守方";
        private static string RowLabel(FormationRow r) => r == FormationRow.Front ? "前排" : r == FormationRow.Back ? "后排" : "中排";
        private static string RowShort(FormationRow r) => r == FormationRow.Front ? "前" : r == FormationRow.Back ? "后" : "中";

        private static string PlaybookRolePrefix(PlaybookRole r)
        {
            switch (r)
            {
                case PlaybookRole.Bait: return "[诱饵] ";
                case PlaybookRole.Flanker: return "[伏兵] ";
                case PlaybookRole.Assassin: return "[斩首] ";
                default: return string.Empty;
            }
        }

        private static string DirLabel(DesignDirection d)
        {
            switch (d)
            {
                case DesignDirection.Assault: return "强袭";
                case DesignDirection.Skirmisher: return "游击";
                case DesignDirection.Bastion: return "堡垒";
                case DesignDirection.Support: return "支援";
                case DesignDirection.Commander: return "指挥";
                default: return "";
            }
        }

        private static string GroupRoleLabel(GroupRole r)
        {
            switch (r)
            {
                case GroupRole.FrontlinePressure: return "正面施压";
                case GroupRole.LureBait: return "诱敌拉扯";
                case GroupRole.FlankAmbush: return "侧翼伏击";
                case GroupRole.GuardCore: return "护核防守";
                case GroupRole.ObjectiveRoam: return "抢点游走";
                default: return "";
            }
        }

        private static string PersonalityLabel(PersonalityTag p)
        {
            switch (p)
            {
                case PersonalityTag.Steady: return "沉稳";
                case PersonalityTag.Aggressive: return "好战";
                case PersonalityTag.Calm: return "冷静";
                case PersonalityTag.Cautious: return "谨慎";
                default: return "";
            }
        }
    }
}
