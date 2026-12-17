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
    /// Stage 1 "High-Frequency Exposed, Low-Frequency Folded" HUD implementing GDD §7.2:
    /// - Top Center: Point A/B capture progress bars, Attacker Tickets, Clock, Clickable Focus buttons + dynamic Airdrop toggle
    /// - Bottom Left: 5 collapsible Valkyrie status cards (Keys 1-5 or click pops up 4-stance menu, auto-collapses on pick)
    /// - Bottom Right: 3 Synergy Policy buttons, 4-step horizontal Tempo bar, Shared Deployment Slots, Pause/0.5x/1x/1.5x/Tab
    /// - Top Right: Compact tactical event feed + Overhead AI Reason Bubbles
    /// - Match Summary overlay on match completion.
    /// </summary>
    public sealed class GreyboxHudController : MonoBehaviour
    {
        private const int MaxUnitCards = 5;

        private GreyboxMatchRunner _runner;
        private Font _font;

        // Top Bar refs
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

        // Bottom Left: 5 Unit Cards + Popup
        private sealed class CardRefs
        {
            public GameObject CardRoot;
            public Button CardButton;
            public Image CardBg;
            public Text HeaderText;
            public Text StanceText;
            public Text BadgeText;
            public Image EnergyFill;
            public RectTransform CautionTick;
            public GameObject PopupRoot;
            public Button[] StanceButtons = new Button[4];
            public Text[] StanceLabels = new Text[4];
            public Button RearguardButton;
        }

        private readonly CardRefs[] _cards = new CardRefs[MaxUnitCards];
        private int _expandedCardIndex = -1;

        // Bottom Right: Synergy / Tempo / Slots / Time
        private readonly Button[] _synergyButtons = new Button[3];
        private readonly Button[] _tempoButtons = new Button[4];
        private Text _synergyStatusText;
        private Text _tempoStatusText;
        private Text _slotsText;
        private readonly Image[] _slotPips = new Image[3];
        private Text _pauseBtnText;
        private Button _btnSpeed05;
        private Button _btnSpeed10;
        private Button _btnSpeed15;
        private Button _btnTacticalTab;

        // Feed & Summary
        private Text _feedText;
        private GameObject _summaryPanel;
        private Text _summaryTitle;
        private Text _summaryBody;

        // World-space projected reason bubble & name styling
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
            BuildBottomLeftCards(root);
            BuildBottomRightGlobalPanel(root);
            BuildSummaryOverlay(root);
        }

        private void BuildTopBar(RectTransform root)
        {
            var panel = CreatePanel("TopBar", root, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -12f), new Vector2(820f, 96f), new Color(0.08f, 0.10f, 0.14f, 0.86f));
            panel.pivot = new Vector2(0.5f, 1f);

            // Point A progress
            _pointAText = CreateText("PointAText", panel, new Vector2(16f, -8f), new Vector2(210f, 24f), "据点 A (守方)", 16, TextAnchor.MiddleLeft);
            var barABg = CreatePanel("BarABg", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(16f, -34f), new Vector2(210f, 14f), new Color(0.75f, 0.22f, 0.24f, 0.9f));
            barABg.pivot = new Vector2(0f, 1f);
            var barAFillRt = CreatePanel("BarAFill", barABg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(0f, 0f), new Color(0.20f, 0.65f, 1.0f, 1f));
            barAFillRt.pivot = new Vector2(0f, 0.5f);
            _barAFill = barAFillRt.GetComponent<Image>();

            // Center Tickets & Clock
            _ticketsText = CreateText("TicketsText", panel, new Vector2(245f, -6f), new Vector2(330f, 28f), "进攻兵力: 24", 20, TextAnchor.MiddleCenter);
            _ticketsText.color = new Color(0.45f, 0.88f, 1f);
            _clockText = CreateText("ClockText", panel, new Vector2(245f, -30f), new Vector2(330f, 22f), "05:00", 15, TextAnchor.MiddleCenter);
            _clockText.color = new Color(0.86f, 0.90f, 0.95f);

            // Point B progress
            _pointBText = CreateText("PointBText", panel, new Vector2(594f, -8f), new Vector2(210f, 24f), "据点 B (守方)", 16, TextAnchor.MiddleRight);
            var barBBg = CreatePanel("BarBBg", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(594f, -34f), new Vector2(210f, 14f), new Color(0.75f, 0.22f, 0.24f, 0.9f));
            barBBg.pivot = new Vector2(0f, 1f);
            var barBFillRt = CreatePanel("BarBFill", barBBg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(0f, 0f), new Color(0.20f, 0.65f, 1.0f, 1f));
            barBFillRt.pivot = new Vector2(0f, 0.5f);
            _barBFill = barBFillRt.GetComponent<Image>();

            // Strategic Focus clickable buttons (GDD §5.1.1)
            _btnFocusA = CreateButton("BtnFocusA", panel, new Vector2(140f, -56f), new Vector2(140f, 32f), "聚焦 A 点", () => _runner?.SetFocus(StrategicFocus.FocusA));
            _btnSplit = CreateButton("BtnSplit", panel, new Vector2(290f, -56f), new Vector2(140f, 32f), "双线拉扯", () => _runner?.SetFocus(StrategicFocus.SplitPush));
            _btnFocusB = CreateButton("BtnFocusB", panel, new Vector2(440f, -56f), new Vector2(140f, 32f), "聚焦 B 点", () => _runner?.SetFocus(StrategicFocus.FocusB));

            // Dynamic Airdrop Priority toggle (hidden until Airdrop warning/available!)
            _btnAirdropPriority = CreateButton("BtnAirdrop", panel, new Vector2(596f, -56f), new Vector2(206f, 32f), "★ 空投优先", () =>
            {
                if (_runner == null || _runner.World == null) return;
                _runner.SetAirdropPriority(!_runner.PlayerCommands.AirdropPriorityActive);
            });
            _airdropBtnText = _btnAirdropPriority.GetComponentInChildren<Text>();
            _btnAirdropPriority.gameObject.SetActive(false);
        }

        private void BuildTopRightFeed(RectTransform root)
        {
            var feedPanel = CreatePanel("TacticalFeed", root, new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(-14f, -14f), new Vector2(400f, 154f), new Color(0.07f, 0.09f, 0.13f, 0.72f));
            feedPanel.pivot = new Vector2(1f, 1f);

            var title = CreateText("FeedTitle", feedPanel, new Vector2(10f, -6f), new Vector2(380f, 22f),
                "战局实况 | WASD平移 右键旋转 滚轮缩放 Space暂停 Tab战术层", 12, TextAnchor.MiddleLeft);
            title.color = new Color(0.68f, 0.82f, 0.96f);

            _feedText = CreateText("FeedBody", feedPanel, new Vector2(10f, -28f), new Vector2(380f, 120f), "", 13, TextAnchor.UpperLeft);
            _feedText.color = new Color(0.92f, 0.95f, 0.98f);
        }

        private void BuildBottomLeftCards(RectTransform root)
        {
            var strip = CreatePanel("UnitCardStrip", root, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(16f, 16f), new Vector2(1010f, 136f), new Color(0.06f, 0.08f, 0.11f, 0.78f));
            strip.pivot = new Vector2(0f, 0f);

            float cardW = 190f;
            float innerW = cardW - 16f;
            float gap = 10f;
            for (int i = 0; i < MaxUnitCards; i++)
            {
                int idx = i;
                var cardRt = CreatePanel($"Card_{i}", strip, new Vector2(0f, 0f), new Vector2(0f, 0f),
                    new Vector2(10f + i * (cardW + gap), 10f), new Vector2(cardW, 116f), new Color(0.14f, 0.18f, 0.24f, 0.94f));
                cardRt.pivot = new Vector2(0f, 0f);

                var cardBtn = cardRt.gameObject.AddComponent<Button>();
                cardBtn.onClick.AddListener(() => ToggleCardPopup(idx));

                var card = new CardRefs
                {
                    CardRoot = cardRt.gameObject,
                    CardButton = cardBtn,
                    CardBg = cardRt.GetComponent<Image>()
                };

                card.HeaderText = CreateText("Header", cardRt, new Vector2(8f, -6f), new Vector2(innerW, 24f), $"[{i + 1}] --", 15, TextAnchor.MiddleLeft);
                card.BadgeText = CreateText("Badge", cardRt, new Vector2(8f, -28f), new Vector2(innerW, 20f), "", 12, TextAnchor.MiddleRight);
                card.BadgeText.color = new Color(1.0f, 0.85f, 0.20f);

                // Energy Bar + Dynamic Caution Tick
                var eBg = CreatePanel("EnergyBg", cardRt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(8f, -54f), new Vector2(innerW, 16f), new Color(0.06f, 0.08f, 0.10f, 1f));
                eBg.pivot = new Vector2(0f, 1f);
                var eFill = CreatePanel("EnergyFill", eBg, new Vector2(0f, 0f), new Vector2(0f, 1f), Vector2.zero, new Vector2(innerW, 0f), new Color(0.22f, 0.78f, 1f, 1f));
                eFill.pivot = new Vector2(0f, 0.5f);
                card.EnergyFill = eFill.GetComponent<Image>();

                var tick = CreatePanel("CautionTick", eBg, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(52f, 0f), new Vector2(3f, 22f), new Color(1f, 0.88f, 0.12f, 1f));
                card.CautionTick = tick;

                card.StanceText = CreateText("StanceText", cardRt, new Vector2(8f, -78f), new Vector2(innerW, 34f), "指令: 正面任务", 13, TextAnchor.UpperLeft);
                card.StanceText.color = new Color(0.84f, 0.90f, 0.96f);

                // Collapsible 4-choice popup above card (hidden by default per GDD §7.2!)
                var popupRt = CreatePanel($"Popup_{i}", cardRt, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(0f, 8f), new Vector2(cardW, 186f), new Color(0.09f, 0.12f, 0.17f, 0.97f));
                popupRt.pivot = new Vector2(0f, 0f);
                card.PopupRoot = popupRt.gameObject;

                for (int s = 0; s < 4; s++)
                {
                    int stanceIdx = s;
                    var sBtn = CreateButton($"StanceBtn_{s}", popupRt, new Vector2(8f, -8f - s * 34f), new Vector2(cardW - 16f, 30f),
                        $"指令 {s + 1}", () =>
                        {
                            _runner?.SetUnitStance(idx, (StanceSlot)stanceIdx);
                            SetExpandedCard(-1);
                        });
                    card.StanceButtons[s] = sBtn;
                    card.StanceLabels[s] = sBtn.GetComponentInChildren<Text>();
                }

                // Rearguard toggle button (only active during Emergency Retreat!)
                card.RearguardButton = CreateButton("BtnRearguard", popupRt, new Vector2(8f, -148f), new Vector2(cardW - 16f, 30f),
                    "撤退中：切换留守断后", () =>
                    {
                        _runner?.ToggleUnitRearguard(idx);
                        SetExpandedCard(-1);
                    });

                popupRt.gameObject.SetActive(false);
                _cards[i] = card;
            }
        }

        private void BuildBottomRightGlobalPanel(RectTransform root)
        {
            var panel = CreatePanel("GlobalTacticsPanel", root, new Vector2(1f, 0f), new Vector2(1f, 0f),
                new Vector2(-16f, 16f), new Vector2(610f, 178f), new Color(0.07f, 0.09f, 0.13f, 0.88f));
            panel.pivot = new Vector2(1f, 0f);

            // Row 1: Synergy Policy (3 choose 1)
            _synergyStatusText = CreateText("SynergyTitle", panel, new Vector2(12f, -6f), new Vector2(360f, 22f), "协同方针（3选1）", 14, TextAnchor.MiddleLeft);
            _slotsText = CreateText("SlotsText", panel, new Vector2(380f, -6f), new Vector2(130f, 22f), "战术部署槽:", 13, TextAnchor.MiddleRight);
            for (int i = 0; i < 3; i++)
            {
                var pip = CreatePanel($"SlotPip_{i}", panel, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(516f + i * 28f, -9f), new Vector2(22f, 16f), new Color(0.25f, 0.85f, 1f, 1f));
                pip.pivot = new Vector2(0f, 1f);
                _slotPips[i] = pip.GetComponent<Image>();
            }

            string[] synNames = { "抱团护核", "同步集火", "诱敌口袋" };
            for (int i = 0; i < 3; i++)
            {
                int synIdx = i;
                _synergyButtons[i] = CreateButton($"BtnSyn_{i}", panel, new Vector2(12f + i * 196f, -32f), new Vector2(188f, 34f),
                    synNames[i], () => _runner?.SetSynergy((SynergyPolicy)synIdx));
            }

            // Row 2: 4-Step Horizontal Tempo Bar (GDD §5.1.3)
            _tempoStatusText = CreateText("TempoTitle", panel, new Vector2(12f, -72f), new Vector2(586f, 22f), "进退节奏（4档滑块）", 14, TextAnchor.MiddleLeft);
            string[] tempoNames = { "1.紧急撤退", "2.集结试探", "3.常规拉锯", "4.全军强开" };
            for (int i = 0; i < 4; i++)
            {
                int level = i + 1;
                _tempoButtons[i] = CreateButton($"BtnTempo_{level}", panel, new Vector2(12f + i * 147f, -96f), new Vector2(140f, 34f),
                    tempoNames[i], () => _runner?.SetTempo((TempoLevel)level));
            }

            // Row 3: Time scale & Camera layer controls
            var pauseBtn = CreateButton("BtnPause", panel, new Vector2(12f, -138f), new Vector2(114f, 30f), "暂停(Space)", () => _runner?.TogglePause());
            _pauseBtnText = pauseBtn.GetComponentInChildren<Text>();
            _btnSpeed05 = CreateButton("Btn05x", panel, new Vector2(132f, -138f), new Vector2(72f, 30f), "0.5x", () => _runner?.SetSpeedScale(0.5f));
            _btnSpeed10 = CreateButton("Btn10x", panel, new Vector2(210f, -138f), new Vector2(72f, 30f), "1.0x", () => _runner?.SetSpeedScale(1.0f));
            _btnSpeed15 = CreateButton("Btn15x", panel, new Vector2(288f, -138f), new Vector2(72f, 30f), "1.5x", () => _runner?.SetSpeedScale(1.5f));
            _btnTacticalTab = CreateButton("BtnTab", panel, new Vector2(368f, -138f), new Vector2(132f, 30f), "全息战术层(Tab)", () => _runner?.ObCamera?.ToggleTacticalLayer());
            CreateButton("BtnRestart", panel, new Vector2(508f, -138f), new Vector2(90f, 30f), "重开对局", () => _runner?.RestartMatch());
        }

        private void BuildSummaryOverlay(RectTransform root)
        {
            var rt = CreatePanel("MatchSummaryOverlay", root, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(760f, 500f), new Color(0.06f, 0.08f, 0.12f, 0.95f));
            _summaryPanel = rt.gameObject;

            _summaryTitle = CreateText("SummaryTitle", rt, new Vector2(24f, -18f), new Vector2(712f, 36f), "赛后复盘", 24, TextAnchor.MiddleCenter);
            _summaryTitle.color = new Color(1f, 0.86f, 0.25f);

            _summaryBody = CreateText("SummaryBody", rt, new Vector2(28f, -66f), new Vector2(704f, 360f), "", 15, TextAnchor.UpperLeft);

            CreateButton("BtnPlayAgain", rt, new Vector2(290f, -442f), new Vector2(180f, 40f), "开始下一局", () =>
            {
                _summaryPanel.SetActive(false);
                _runner?.RestartMatch();
            });

            _summaryPanel.SetActive(false);
        }

        private void ToggleCardPopup(int index)
        {
            SetExpandedCard(_expandedCardIndex == index ? -1 : index);
        }

        private void SetExpandedCard(int index)
        {
            _expandedCardIndex = index;
            for (int i = 0; i < MaxUnitCards; i++)
            {
                if (_cards[i]?.PopupRoot != null)
                {
                    _cards[i].PopupRoot.SetActive(i == _expandedCardIndex);
                }
            }
        }

        private void Update()
        {
            if (_runner == null || _runner.World == null) return;

            HandleCardHotkeys();
            RefreshTopBar();
            RefreshUnitCards();
            RefreshGlobalPanel();
            RefreshFeedAndSummary();
        }

        private void HandleCardHotkeys()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            if (kb.digit1Key.wasPressedThisFrame) ToggleCardPopup(0);
            else if (kb.digit2Key.wasPressedThisFrame) ToggleCardPopup(1);
            else if (kb.digit3Key.wasPressedThisFrame) ToggleCardPopup(2);
            else if (kb.digit4Key.wasPressedThisFrame) ToggleCardPopup(3);
            else if (kb.digit5Key.wasPressedThisFrame) ToggleCardPopup(4);
            else if (kb.escapeKey.wasPressedThisFrame) SetExpandedCard(-1);
        }

        private void RefreshTopBar()
        {
            var w = _runner.World;
            var cmd = _runner.PlayerCommands;

            _pointAText.text = $"据点 A ({OwnerLabel(w.PointA.Owner)}) {w.PointA.AttackerProgress:F0}%";
            _pointBText.text = $"据点 B ({OwnerLabel(w.PointB.Owner)}) {w.PointB.AttackerProgress:F0}%";
            _barAFill.rectTransform.sizeDelta = new Vector2(210f * (w.PointA.AttackerProgress / 100f), 0f);
            _barBFill.rectTransform.sizeDelta = new Vector2(210f * (w.PointB.AttackerProgress / 100f), 0f);

            _ticketsText.text = $"进攻兵力值: {w.AttackerTickets} / {w.Config.AttackerStartingTickets}";
            float remain = Mathf.Max(0f, w.Config.MatchDurationSeconds - w.MatchTime);
            int mins = Mathf.FloorToInt(remain / 60f);
            int secs = Mathf.FloorToInt(remain % 60f);
            _clockText.text = $"剩余 {mins:D2}:{secs:D2}" + (w.RecommendFastForward ? "  [敌方团灭·可切1.5x]" : "");

            SetBtnHighlight(_btnFocusA, !cmd.AirdropPriorityActive && cmd.Focus == StrategicFocus.FocusA);
            SetBtnHighlight(_btnSplit, !cmd.AirdropPriorityActive && cmd.Focus == StrategicFocus.SplitPush);
            SetBtnHighlight(_btnFocusB, !cmd.AirdropPriorityActive && cmd.Focus == StrategicFocus.FocusB);

            // Dynamic situational Airdrop button (GDD §5.1.1)
            bool showDrop = w.Airdrop.State.IsWarningOrAvailable;
            if (_btnAirdropPriority.gameObject.activeSelf != showDrop)
            {
                _btnAirdropPriority.gameObject.SetActive(showDrop);
            }
            if (showDrop)
            {
                string phaseTxt = w.Airdrop.State.Phase == AirdropPhase.Warning
                    ? $"空投预警 {w.Airdrop.State.CountdownTimer:F0}s"
                    : $"空投落地 {w.Airdrop.State.CountdownTimer:F0}s";
                _airdropBtnText.text = (cmd.AirdropPriorityActive ? "★[已选] " : "★ ") + phaseTxt;
                SetBtnHighlight(_btnAirdropPriority, cmd.AirdropPriorityActive, new Color(0.88f, 0.66f, 0.12f, 1f));
            }
        }

        private void RefreshUnitCards()
        {
            var cmd = _runner.PlayerCommands;
            for (int i = 0; i < MaxUnitCards; i++)
            {
                var u = _runner.GetPlayerUnitBySquadIndex(i);
                var c = _cards[i];
                if (c == null) continue;
                if (u == null)
                {
                    if (c.CardRoot != null) c.CardRoot.SetActive(false);
                    continue;
                }
                if (c.CardRoot != null && !c.CardRoot.activeSelf) c.CardRoot.SetActive(true);

                string pers = PersonalityLabel(u.Personality);
                string status = u.IsAlive ? $"{u.EnergyPercent:F0}%" : $"复活 {u.RespawnTimer:F1}s";
                c.HeaderText.text = $"[{i + 1}] {u.Spec.DisplayName} ({pers}) {status}";

                // Badge: Independent action OR Rearguard OR Carried Airdrop
                if (!u.IsAlive) c.BadgeText.text = "弹射出局";
                else if (u.HoldRearguardOverride) c.BadgeText.text = "断后留守中";
                else if (u.CarriedAirdrop != AirdropItemType.None) c.BadgeText.text = "携带空投中";
                else if (u.IsOperatingIndependently) c.BadgeText.text = "独立行动中";
                else c.BadgeText.text = u.CurrentActionLabel;

                // Energy fill & dynamic caution tick
                const float barW = 174f;
                float pct = Mathf.Clamp01(u.EnergyPercent / 100f);
                c.EnergyFill.rectTransform.sizeDelta = new Vector2(barW * pct, 0f);
                c.EnergyFill.color = !u.IsAlive
                    ? new Color(0.35f, 0.35f, 0.38f, 1f)
                    : u.IsBelowCaution
                        ? new Color(1.0f, 0.62f, 0.18f, 1f)
                        : new Color(0.22f, 0.78f, 1f, 1f);
                c.CautionTick.anchoredPosition = new Vector2(barW * Mathf.Clamp01(u.EffectiveCautionThreshold / 100f), 0f);

                var activeStance = u.GetActiveStanceSpec();
                string cdTxt = u.StanceSwitchCooldown > 0.1f ? $" (CD {u.StanceSwitchCooldown:F1}s)" : "";
                c.StanceText.text = $"当前: 【{activeStance.Name}】{cdTxt}\n警戒线: {u.EffectiveCautionThreshold:F0}%";

                // Refresh popup options if expanded
                if (_expandedCardIndex == i)
                {
                    for (int s = 0; s < 4; s++)
                    {
                        var sp = u.Spec.Stances[s];
                        string tag = sp.IsDetached ? "[脱队] " : "";
                        c.StanceLabels[s].text = $"{tag}{sp.Name}";
                        SetBtnHighlight(c.StanceButtons[s], (int)u.ActiveStance == s);
                        c.StanceButtons[s].interactable = u.StanceSwitchCooldown <= 0.01f || (int)u.ActiveStance == s;
                    }
                    c.RearguardButton.gameObject.SetActive(cmd.Tempo == TempoLevel.EmergencyRetreat);
                    c.RearguardButton.GetComponentInChildren<Text>().text = u.HoldRearguardOverride
                        ? "取消断后（恢复撤退）"
                        : "放飞该单位留守断后";
                }
            }
        }

        private void RefreshGlobalPanel()
        {
            var cmd = _runner.PlayerCommands;

            // Deployment slot pips
            for (int i = 0; i < 3; i++)
            {
                float fill = Mathf.Clamp01(cmd.DeploymentSlots - i);
                _slotPips[i].color = fill >= 0.99f
                    ? new Color(0.24f, 0.90f, 1.0f, 1f)
                    : Color.Lerp(new Color(0.20f, 0.24f, 0.30f, 1f), new Color(0.24f, 0.56f, 0.72f, 1f), fill);
            }
            _slotsText.text = $"部署槽 {cmd.DeploymentSlots:F1}/3";

            string synExtra = cmd.SynergyWindowTimer > 0f
                ? $"  ★协同窗口激活 ({cmd.SynergyWindowTimer:F1}s)!"
                : cmd.SynergySwitchCooldown > 0.1f
                    ? $"  (高频切换需1部署槽, 免费CD {cmd.SynergySwitchCooldown:F0}s)"
                    : "  (可免费切换)";
            _synergyStatusText.text = "协同方针" + synExtra;

            for (int i = 0; i < 3; i++)
            {
                SetBtnHighlight(_synergyButtons[i], (int)cmd.Synergy == i);
            }

            string tempoExtra = cmd.Tempo == TempoLevel.FullPush
                ? $"  ★全军强开剩余 {cmd.FullPushRemainingTimer:F1}s 后自动回落"
                : cmd.Tempo == TempoLevel.EmergencyRetreat
                    ? "  ★全员安全回补后自动转入【集结试探】"
                    : cmd.TempoSwitchCooldown > 0.1f
                        ? $"  (切换CD {cmd.TempoSwitchCooldown:F1}s)"
                        : "";
            _tempoStatusText.text = "进退节奏" + tempoExtra;

            for (int i = 0; i < 4; i++)
            {
                int level = i + 1;
                Color activeCol = level == 1
                    ? new Color(0.18f, 0.68f, 0.42f, 1f)
                    : level == 4
                        ? new Color(0.90f, 0.30f, 0.24f, 1f)
                        : new Color(0.22f, 0.58f, 0.92f, 1f);
                SetBtnHighlight(_tempoButtons[i], (int)cmd.Tempo == level, activeCol);
            }

            _pauseBtnText.text = _runner.IsPaused ? "继续(Space)" : "暂停(Space)";
            SetBtnHighlight(_btnSpeed05, !_runner.IsPaused && Mathf.Approximately(_runner.SimSpeedScale, 0.5f));
            SetBtnHighlight(_btnSpeed10, !_runner.IsPaused && Mathf.Approximately(_runner.SimSpeedScale, 1.0f));
            SetBtnHighlight(_btnSpeed15, !_runner.IsPaused && Mathf.Approximately(_runner.SimSpeedScale, 1.5f));
            SetBtnHighlight(_btnTacticalTab, _runner.ObCamera != null && _runner.ObCamera.IsTacticalMode);
        }

        private void RefreshFeedAndSummary()
        {
            var feed = _runner.RecentEventLog;
            var sb = new StringBuilder(256);
            for (int i = 0; i < feed.Count; i++)
            {
                sb.AppendLine(feed[i]);
            }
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
                sum.AppendLine("阵营  机娘          有效耗能输出   击坠/出局   空投   保票撤退   占点时长");
                sum.AppendLine("--------------------------------------------------------------------------");
                for (int i = 0; i < w.Units.Count; i++)
                {
                    var u = w.Units[i];
                    string side = u.Team == TeamSide.Attacker ? "攻方" : "守方";
                    sum.AppendLine($"{side}  {u.Spec.DisplayName,-8}   {u.Stats.EffectiveDamageDealt,8:F0}     {u.Stats.EjectionsCaused}/{u.Stats.TimesEjected,-6}   {u.Stats.AirdropsSecured,-4}   {u.Stats.SuccessfulRetreats,-6}   {u.Stats.CaptureSeconds:F1}s");
                }
                _summaryBody.text = sum.ToString();
            }
        }

        private void OnGUI()
        {
            if (_runner == null || _runner.World == null) return;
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

            // Draw compact overhead nameplates & AI attribution bubbles (GDD §7.3)
            for (int i = 0; i < _runner.World.Units.Count; i++)
            {
                var u = _runner.World.Units[i];
                if (!u.IsAlive) continue;
                if (!_runner.UnitViews.TryGetValue(u.UnitId, out var view)) continue;

                Vector3 screen = cam.WorldToScreenPoint(view.OverheadWorldPos);
                if (screen.z <= 0f) continue;

                float guiX = screen.x;
                float guiY = Screen.height - screen.y;

                _nameTagStyle.normal.textColor = u.Team == TeamSide.Attacker
                    ? new Color(0.75f, 0.93f, 1f)
                    : new Color(1f, 0.74f, 0.74f);
                GUI.Label(new Rect(guiX - 55f, guiY - 22f, 110f, 20f), u.Spec.DisplayName, _nameTagStyle);

                if (!string.IsNullOrEmpty(view.ActiveBubbleText) && Time.unscaledTime < view.BubbleExpireTime)
                {
                    GUI.Box(new Rect(guiX - 88f, guiY - 48f, 176f, 24f), view.ActiveBubbleText, _bubbleStyle);
                }
            }
        }

        // --- UI Factory Helpers ---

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
