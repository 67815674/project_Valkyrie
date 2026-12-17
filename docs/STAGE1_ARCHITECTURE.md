# 阶段一：Unity 3D 灰盒验证 — 技术架构与实施规划

> 基线策划：[docs/GDD.md](GDD.md)（v1.1）  
> 决策与细调：[docs/DECISIONS.md](DECISIONS.md)

---

## 1. 阶段一目标与验收标准

依据 GDD §8.2 与 §8.3，阶段一专注验证玩法闭环与 3D OB 控盘体验，验收标准如下：

1. **1 张可玩单战区双点白盒地图**：包含进攻方/防守方出生与固定维修点、A/B 核心据点、咽喉口、制高点、侧翼通道、中立空投区、预设掩体槽位（Cover Slots）及指挥障碍生成槽（Barrier Slots）。
2. **5 名代表五大设计方向的原型机娘**（强袭 / 游击 / 堡垒 / 支援 / 指挥），默认支持 **5v5 满编上场及自由配队**（对应 HUD 底部 5 张状态卡，细调见 [DECISIONS.md#D-005](DECISIONS.md)）。
3. **完整跑通核心循环**：
   - 唯一能量条（伤害 + 技能 + 推进共用、动态警戒线、维修回补、归零出局扣进攻方兵力值）。
   - Utility AI 自主决策、动作粘性滞后、性格标签差异、自主触发技能与归因事件日志/简易气泡。
   - 双层正交纯战术指令（全局：战略焦点 + 空投优先 + 3 选 1 协同方针 + 4 档进退节奏 + 共享部署槽；单兵：2 通用 + 2 专属持续态）及三层优先级与自动回弹。
   - 3D 表现分离（胶囊体 + 朝向指示、NavMesh 槽位移动、高台跃迁曲线、插槽能量墙 + `NavMeshObstacle`）。
   - OB 导播镜头（45°–60° 默认斜俯视 + `Tab` 全息战术俯视层 + `0.5x` 缓速 / 自由旋转战术暂停）与“高频直露、低频折叠”的极简灰盒 HUD。
4. **数值可调与自动化验证**：核心参数配置化（ScriptableObject / JSON），配套 EditMode 单元测试验证关键机制，支持压测 GDD §8.2 四大核心数值区间。

---

## 2. 技术栈与运行环境

- **Unity 版本**：`Unity 6000.7.0f1`（已检测到本地安装）
- **渲染管线**：建议 **URP 3D**（阶段一用简单 Lit/Unlit 纯色材质做灰盒，阶段二可无痛接入 X-Ray 透视描边 Render Feature 与三渲二卡通着色器）
- **核心官方包**：
  - `com.unity.ai.navigation`（`NavMeshSurface`、`NavMeshAgent`、`NavMeshObstacle`）
  - `com.unity.test-framework`（EditMode / PlayMode 单元测试）
  - `com.unity.ugui` + `TextMeshPro`（阶段一快速搭建高响应 HUD）

---

## 3. 程序集与目录分层设计

通过 Unity Assembly Definition（`.asmdef`）在编译期强制隔离逻辑与表现，保证核心战斗模拟 100% 脱离 `UnityEngine`：

```text
ValkyrieUnity/
└── Assets/
    ├── _Project/
│   ├── Scripts/
│   │   ├── Simulation/                 # [Valkyrie.Simulation.asmdef] 纯 C#，零 UnityEngine 依赖
│   │   │   ├── Core/                   # SimWorld, SimClock, SimEventBus, DeterministicRng
│   │   │   ├── Map/                    # TacticalGraph, TacticalNode, TacticalEdge, CoverSlot, BarrierSlot
│   │   │   ├── Units/                  # UnitSpec, UnitState, ArchetypeTag, PersonalityTag, SkillSpec
│   │   │   ├── Commands/               # GlobalCommandState, UnitStance, CommandPriorityResolver, DeploymentSlots
│   │   │   ├── AI/                     # UtilityBrain, ActionCandidate, ActionScorers, SynergyCoordinator
│   │   │   ├── Combat/                 # CombatFormula, DamageContext, StatusEffect, AirdropSystem
│   │   │   └── Match/                  # MatchDirector, CapturePointState, TicketSystem, MatchStats
│   │   │
│   │   ├── UnityBridge/                # [Valkyrie.UnityBridge.asmdef] 依赖 Simulation + UnityEngine + AI.Navigation
│   │   │   ├── Bootstrap/              # MatchRunner, GreyboxMatchConfig, PrototypeRosterFactory
│   │   │   ├── Config/                 # ScriptableObject 配置桥接（映射到 Simulation 数据结构）
│   │   │   ├── Map/                    # TacticalNodeAuthoring, CoverSlotAuthoring, BarrierSlotView, ArenaRegistry
│   │   │   ├── Units/                  # UnitActorView, SlotNavMover, JumpArcController, SimpleEnergyWorldBar
│   │   │   ├── Camera/                 # OBCameraController, TacticalLayerOverlay, TimeScaleController
│   │   │   └── Debug/                  # TacticalGraphGizmoRenderer, CombatBeamDebugView, ReasonBubbleView
│   │   │
│   │   ├── UI/                         # [Valkyrie.UI.asmdef] 依赖 Simulation + UnityBridge + uGUI
│   │   │   ├── TopBarHud.cs            # A/B 占领进度、兵力值、计时、战略焦点直点、动态空投开关
│   │   │   ├── UnitCardStrip.cs        # 底部 5 张折叠机娘卡（快捷键 1–5 弹出 4 选 1 菜单）
│   │   │   ├── GlobalTacticsPanel.cs   # 3 选 1 协同方针、4 档节奏滑块、部署槽、暂停/0.5x/1x/1.5x
│   │   │   └── MatchSummaryPanel.cs    # 灰盒复盘数据面板（耗能输出/空投/占点/保票统计）
│   │   │
│   │   └── Editor/                     # [Valkyrie.Editor.asmdef]
│   │       └── GreyboxArenaBuilder.cs  # 一键生成单战区双点 3D 灰盒场景、NavMesh 与节点图配置
│   │
│   ├── Configs/                        # ScriptableObject 数值资产（原型角色、技能、全局规则）
│   ├── Prefabs/                        # 灰盒胶囊体、障碍墙、空投箱、据点圈、HUD 预制体
│   ├── Materials/                      # 低饱和度灰白场景材质 + 高饱和度阵营/投影材质
│   └── Scenes/
│       └── Greybox_Sector01.unity      # 阶段一主验证场景
│
└── Tests/
    └── EditMode/                       # [Valkyrie.Tests.EditMode.asmdef] 纯逻辑自动化测试
        ├── CombatFormulaTests.cs
        ├── CommandPriorityTests.cs
        ├── UtilityBrainTests.cs
        └── MatchFlowTests.cs
```

---

## 4. 核心模块设计映射（对照 GDD）

### 4.1 确定性模拟核心（`Valkyrie.Simulation`）

- **固定步长驱动**：`SimWorld.Tick(float dt)` 建议采用 `10 Hz` 或 `20 Hz` 逻辑步进（`dt = 0.05s`），由 Unity 层按当前 `TimeScale`（`0x / 0.5x / 1x / 1.5x`）累积推进；Utility AI 决策默认 `1 Hz`（每 `1.0s` 评估一次，状态突变如受控/跌破警戒线/切换紧急撤退时支持立即重算）。
- **事件驱动表现层**：`SimWorld` 对外发布结构化事件（`UnitMovedToSlot`、`ShotFired`、`SkillTriggered(reason)`、`BarrierSpawned/Destroyed`、`UnitEjected`、`AirdropWarned/Dropped/Picked`、`TempoAutoReverted`），Unity 层仅订阅事件播放表现与刷新 HUD。

### 4.2 战术节点网络（GDD §2.2 & §6.2–6.3）

- **节点类型**：`CaptureA`、`CaptureB`、`Choke`、`HighGround`、`Flank`、`RepairStation`、`AirdropZone`。
- **边属性**：连接关系、移动距离、是否需要高机动跃升（如直上高台）、直瞄视野标记（LOS）以及可选绑定的 `BarrierSlotId`。
- **插槽化障碍**：指挥机娘释放障碍技时，直接在逻辑层将目标 `BarrierSlotId` 置为激活（记录耐久与剩余时长），对应边的通行性与直瞄火力线立即切断；敌方集火摧毁障碍或超时后自动恢复。
- **掩体槽位（Cover Slots）**：每个节点下挂若干 3D 锚点槽位（带掩体朝向与减伤系数），单位转点时向节点申请空闲槽位，释放旧槽位，杜绝多个胶囊体重叠挤作一团。

### 4.3 5 名灰盒原型机娘（GDD §4.2 & §8.2）

在 5v5 灰盒对局中，双方默认派出以下 5 名原型机娘全员上场（支持赛前自定义镜像或非对称重复组队测试）：

| 原型代号 | 设计方向 | 默认性格 | 专属指令 A / B | 核心自主技能（示例） |
| :--- | :--- | :--- | :--- | :--- |
| **Valk-01 突袭刃** | 强袭 | 好战型 | `强突破口` / `反游击护航` | 短距喷射突进 + 广域近战爆发（高跟踪克制闪避） |
| **Valk-02 苍隼** | 游击 | 冷静型 | `空投专抢`（脱队）/ `后排猎杀`（脱队） | 高速跃迁/侧翼切入 + 贴脸打断远程瞄准 |
| **Valk-03 铁壁** | 堡垒 | 沉稳型 | `咽喉架设` / `据点钉子` | 架设模式（正面高减伤 + 高密压制火力，移速大降） |
| **Valk-04 长弓** | 支援 | 谨慎型 | `高台反甲` / `贴队护卫` | 制高点穿甲狙击 + 视野标定（提供破甲/命中增益） |
| **Valk-05 调度者** | 指挥 | 冷静型 | `地形切割` / `协同增幅` | 咽喉能量屏障（低耗高频、带场上上限与耐久）+ 团队加速/集火标记 |

### 4.4 双层控制与优先级结算（GDD §5）

- **全局状态**：
  - `StrategicFocus`：`FocusA | FocusB | SplitPush` + 动态覆盖 `AirdropPriority`（空投落地被拾取或消失后自动回弹）。
  - `SynergyPolicy`：`ProtectCore | SyncBurst | AmbushPocket`（切入窗口触发 3–6 秒临时协同权重覆写）。
  - `TempoLevel`：`1: EmergencyRetreat | 2: ProbeRegroup | 3: NormalSkirmish | 4: FullPush`
    - 档位 `1`：全员脱战并回能至安全线后自动转 `2`；
    - 档位 `4`：持续 `15–20s` 或据点易手/局部清敌后自动回落 `3`。
  - `DeploymentSlots`：默认上限 `3` 点并随时间回复；温和切换（`2 ↔ 3`）仅走短 CD（`3–5s`），极端档位（`1 / 4`）与高频切换协同方针消耗部署槽。
- **三层防冲突规则**：
  1. `EmergencyRetreat` 强制覆写全队目标为维修点撤退（除非玩家在撤退期间二次点击某机娘卡片开启“留守断后”覆写）。
  2. 单位启用带 `IsDetached = true` 的专属指令（如 `空投专抢`、`后排猎杀`）时，在 `FocusA/B` 与 `ProbeRegroup` 下不受主力聚拢约束，并在状态卡显示“独立行动中”。
  3. 非脱队单位在 `SyncBurst` 窗口开启或 `AmbushPocket` 收口瞬间，由协同协议短暂接管目标权重 `3–6s`。

### 4.5 Utility AI 与空间交火公式（GDD §6.1–6.2）

- **效用打分**：`Score = BaseSituation + PersonalityMod + GlobalStrategyWeight + UnitStanceMod + HysteresisBonus`
- **动态能量警戒线**：`EffectiveCaution = Clamp(Base30% + StanceOffset + TempoOffset + PersonalityOffset, 5%, 85%)`；能量低于警戒线时自动屏蔽高耗能主动技能，抬高寻找掩体与撤回维修点评分。
- **空间伤害公式**：
  `EffectiveDamage = BasePower × RangeFalloff × TerrainMod × MobilityEvasionMod × ArmorPenMod`

---

## 5. 阶段一迭代里程碑

| 里程碑 | 交付内容 | 核心验证目标 |
| :--- | :--- | :--- |
| **M0：工程初始化** | 创建 Unity `6000.7.0f1` 工程、配置 `.asmdef`、`.gitignore` 与测试框架 | 工程可无警告编译，EditMode 测试可正常运行 |
| **M1：纯 C# 核心模拟闭环** | 节点图、唯一能量条、空间公式、5 原型数据、Utility AI、双层指令与优先级 + EditMode 单测 | 无画面下即可跑通完整 5v5 单战区攻防并验证克制链与指令回弹 |
| **M2：一键 3D 灰盒白盒战场** | `GreyboxArenaBuilder` 生成双点地形（高低台/咽喉/侧翼/维修点/空投区）、烘焙 NavMesh、胶囊体单位与插槽障碍墙 | 5v5 胶囊体在 3D 地形按节点槽位自主交火、撤退回补、放墙断路、抢空投 |
| **M3：OB 导播镜头与时间控制** | 45°–60° 斜俯视镜头、`Tab` 全息战术俯视层、节点/连线 Gizmo、暂停自由旋转 + `0.5x/1x/1.5x` 变速 | 验证“导播 + 教练席”视角下的空间读盘效率 |
| **M4：双层指令 HUD 与因果反馈** | 顶部战区条 + 底部 5 折叠卡（1–5 快捷键）+ 协同/节奏滑块/部署槽 + 3D 简易悬浮能量条与技能归因气泡 | 完整可玩灰盒 Demo，验证低负担交互与战略变阵手感 |
| **M5：MVP 数值压测与复盘** | 赛前 5v5 选人/阵营预设、赛后数据面板、集中调优 GDD §8.2 四项核心参数 | 达成单波团战 `15–30s`、保票与丢点博弈成立、指挥控场不罚站 |
