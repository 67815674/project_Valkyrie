# 阶段一：Unity 3D 灰盒验证 — 技术架构与实施规划

> 基线策划：[docs/GDD.md](GDD.md)（v1.2）  
> 决策与细调：[docs/DECISIONS.md](DECISIONS.md)（D-001～D-006）

---

## 1. 阶段一目标与验收标准

依据 GDD §8.2 与 §8.3，阶段一专注验证玩法闭环与 3D OB 控盘体验，验收标准如下：

1. **1 张可玩单战区双点白盒地图**：包含进攻方/防守方出生与固定维修点、A/B 核心据点、咽喉口、制高点、侧翼通道、中立空投区、预设掩体槽位（Cover Slots）及指挥障碍生成槽（Barrier Slots）。
2. **5 名代表五大设计方向的原型机娘**（强袭 / 游击 / 堡垒 / 支援 / 指挥），默认支持 **5v5 满编上场及自由配队**（对应 HUD 底部 5 张状态卡，细调见 [DECISIONS.md#D-005](DECISIONS.md)）。
3. **完整跑通核心循环**：
   - 唯一能量条（伤害 + 技能 + 推进共用、临时护盾优先吸收、动态警戒线、维修回补、归零出局扣进攻方兵力值）与**情绪值（`0–100` 三段式充能/缓冲/衰减）+ 单按钮【激励】**。
   - **道具卡牌化与随机空投**（开局自选 `1–2` 张，手牌上限 `4` 张；4 张首批规则卡 `应急屏障 / EMP干扰雷 / 烟幕阻断弹 / 应急能源包`；随机点位空投发放新卡或触发 `全队过载 / 战区疾行` Buff）。
   - **战前战术板 + 局中战术暂停**（阵营/5v5 选人、阵型预设与 3 排、A/B 战术分组及 5 种职责、主战术 3 选 1、重点集火、对位盯防）。
   - 响应式 Utility AI（`0.35s` 周期 + 即时威胁重算、近战贴身突击、喷射闪避、安全避险撤退）+ **小队战术导演 `SquadPlaybookDirector`**（`诱敌包围` 3 阶段与 `重点击杀`）+ **交叉火力围殴倍率**。
   - 3D 表现分离（胶囊体 + 朝向/光刃指示、NavMesh 槽位移动、高台跃迁曲线、插槽能量墙 + `NavMeshObstacle`、烟幕球、激励/重点集火光环、卡牌地面预览圈）。
   - OB 导播镜头（45°–60° 默认斜俯视 + `Tab` 全息战术俯视层 + 卡牌瞄准自动 `0.4x` 缓速 + 自由旋转 `Space` 战术暂停）与精简高响应 HUD（5 张机娘情绪卡 + 4 槽道具手牌区 + 右下控制区）。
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
│   │   │   ├── Core/                   # SimBalanceConfig, SimEvents, SimMath, TacticalCardSystem
│   │   │   ├── Map/                    # TacticalGraph (含烟幕/高度/屏障/槽位), GreyboxSector01MapFactory
│   │   │   ├── Units/                  # UnitModels (UnitSpec, UnitState 含情绪/护盾/排位/分组, PrototypeRosterFactory)
│   │   │   ├── Commands/               # CommandSystem (TeamCommandState 含手牌/Buff/主战术/盯防/集火, CommandPriorityResolver)
│   │   │   ├── AI/                     # UtilityBrain, OpponentCoachAI, TacticalPlaybookSystem (SquadPlaybookDirector)
│   │   │   ├── Combat/                 # CombatAndAirdrop (CombatResolver 含交叉火力/护盾, AirdropSystem)
│   │   │   └── Match/                  # SimWorld (确定性主循环、情绪激励、打牌、Buff、Coach 用卡)
│   │   │
│   │   ├── UnityBridge/                # [Valkyrie.UnityBridge.asmdef] 依赖 Simulation + UnityEngine + InputSystem + uGUI
│   │   │   ├── Bootstrap/              # GreyboxMatchRunner (战前预览/开战、激励、卡牌瞄准与0.4x缓速、战术暂停)
│   │   │   ├── Core/                   # SimConversions, GreyboxMaterialUtil (URP安全材质与CJK字体)
│   │   │   ├── Map/                    # GreyboxArenaRuntime (白盒地形、NavMesh、烟幕球、动态空投光柱、屏障高亮)
│   │   │   ├── Units/                  # UnitActorView (胶囊体、3D能量/护盾/情绪条、激励/集火光环、拾取触发器)
│   │   │   ├── Camera/                 # OBCameraController (45-60°OB视角、Tab战术层、卡牌瞄准输入拦截)
│   │   │   └── Debug/                  # CombatVfxView (弹道、近战弧光、闪避拖尾、波纹爆发、预览圈/伏击圈/盯防连线)
│   │   │
│   │   ├── UI/                         # [Valkyrie.UI.asmdef] 依赖 Simulation + UnityBridge + InputSystem + uGUI
│   │   │   └── GreyboxHudController.cs # 顶栏、5张情绪卡、4槽拖拽手牌、右下控制、战前战术板、战术暂停面板、结算面板
│   │   │
│   │   └── Editor/                     # [Valkyrie.Editor.asmdef]
│   │       └── GreyboxSceneBuilder.cs  # 一键生成单战区双点 3D 灰盒场景与 180s 无头平衡报告
│   │
│   └── Scenes/
│       └── Greybox_Sector01.unity      # 阶段一主验证场景
│
└── Tests/
    └── EditMode/                       # [Valkyrie.Tests.EditMode.asmdef] 纯逻辑自动化测试
        └── SimulationCoreTests.cs      # 20 项 EditMode 单元测试（含 D-004～D-006 全部核心机制）
```

---

## 4. 核心模块设计映射（对照 GDD）

### 4.1 确定性模拟核心（`Valkyrie.Simulation`）

- **固定步长驱动**：`SimWorld.Tick(float dt)` 采用 `20 Hz` 逻辑步进（`dt = 0.05s`），由 Unity 层按有效倍率（`0x / 0.4x(瞄准卡牌) / 0.5x / 1x / 1.5x / 2x`）累积推进；Utility AI 决策周期为 **`0.35s`**（受集火、跌破警戒线、触发激励、打牌或剧本收口时支持立即重算）。
- **事件驱动表现层**：`SimWorld` 对外发布结构化事件（`ShotFired`、`MeleeSlash`、`UnitDodged`、`SkillTriggered`、`UnitMovedSlot`、`BarrierSpawned/Destroyed`、`SmokeDeployed`、`AirdropWarned/Spawned/Picked/Delivered`、`EmotionReady`、`UnitInspired`、`CardDealt`、`CardPlayed`、`TeamBuffApplied`、`PlaybookPhaseChanged`、`CrossfireTriggered`、`TempoAutoReverted`、`SynergyWindowTriggered`、`PointOwnerChanged`、`UnitEjected/Respawned`、`MatchEnded`、`ReasonBubble`），Unity 层仅订阅事件播放表现与刷新 HUD。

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

### 4.4 战前/暂停编排、卡牌与情绪激励（D-006）

- **战前与战术暂停配置**（存储于 `TeamCommandState` 与 `UnitState`，支持 `Space` 暂停即时修改）：
  - `MainTactic`：`BalancedSkirmish | LureAndAmbush | FocusedAssassination`（自动同步映射底层 `SynergyPolicy` 并重置导演状态）。
  - `FormationPreset` 与 `FormationRow`（`Front / Mid / Back`）：控制 `TacticalGraph.ReserveSlot` 前后排偏好及轻量攻防修正。
  - `TacticalGroupId`（`0 = A 主力组`，`1 = B 机动组`）与 `GroupRole`（`FrontlinePressure | LureBait | FlankAmbush | GuardCore | ObjectiveRoam`）。
  - `PriorityTargetUnitId`（重点集火目标）与 `MarkingTargets[5]`（对位盯防目标，阵亡/回修/低能自动兜底回落）。
- **道具卡牌与团队 Buff**：
  - `CardHand`（上限 `4` 张，开局自选 `1–2` 张），通过 `SimWorld.TryPlayCard(...)` 结算 `EmergencyBarrier`、`EmpGrenade`、`SmokeScreen`、`EnergyBattery`。
  - 随机点位空投通过 `HandleCardOrBuffAirdropPickup` 按 `AirdropCardChance`（`0.65`）发卡（满手牌溢流转为全队回能/情绪）或触发 `TeamOverload` / `BattlefieldHaste`。
- **情绪值与单按钮激励**：
  - `UnitState.Emotion`（`0–100`）按三段式更新（`1.35s` 内交火上升、`1.35s–3.5s` 缓冲、`> 3.5s` 缓慢衰减）；满值时由 `SimWorld.TryInspireUnit(...)` 触发单一【激励】并根据当前定位/状态自动附带护盾、脉冲或短时免耗能过载。
- **保留兼容的三层防冲突规则**：`TeamCommandState` 仍保留 `StrategicFocus`（含动态 `AirdropPriority`）、`TempoLevel`（含自动回弹与 `EmergencyRetreat` 兜底）、`DeploymentSlots` 与 `CommandPriorityResolver` 三层优先级，确保 16 项旧单测与兜底紧急撤退稳定运行。

### 4.5 Utility AI、小队战术导演与空间交火公式（GDD §6.1–6.2）

- **效用打分**：`Score = BaseSituation + PersonalityMod + GlobalAndPlaybookWeight + FormationGroupMarkFocusMod + HysteresisBonus`
- **小队战术导演（`SquadPlaybookDirector`）**：驱动 `LureAndAmbush`（`Setup → Pull → Spring`，含超时自动转 `FallbackPush`）与 `FocusedAssassination`（`2+` 友军可达时触发同步斩首窗口）。
- **交叉火力与近战/烟幕**：复用 `RecentAttackerMask` 统计 `1.5s` 窗口内不同攻击者数（2 人 `+16%` 增伤 / 闪避 `×0.72`；3+ 人 `+32%` 增伤 / 闪避 `×0.50` / 掩体减伤失效）；`TacticalNode.SmokeTimer > 0` 时切断进出及穿越该节点的远程 `HasLineOfSight`；`FindClosestNodeId` 引入 Y 轴高度差惩罚防止地面单位近战误吸附高台节点。
- **动态能量警戒线**：`EffectiveCaution = Clamp(Base36% + StanceOffset + FormationOffset + TempoOffset + PersonalityOffset + InspireOffset, 8%, 80%)`。
- **空间伤害公式**：
  `EffectiveDamage = BasePower × RangeFalloff × TerrainMod × MobilityEvasionMod × ArmorPenMod × BuffAndCrossfireMult`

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
