# Project Valkyrie — 多设备共享项目进度看板

> 本文件作为 **Antigravity 多设备协作的共享进度锚点**，随 Git 仓库同步。  
> 规则约束见 [AGENTS.md](../AGENTS.md)，设计细调见 [DECISIONS.md](DECISIONS.md)，基线策划见 [GDD.md](GDD.md)，阶段一架构见 [STAGE1_ARCHITECTURE.md](STAGE1_ARCHITECTURE.md)。

- **当前开发阶段**：阶段一 — Unity 3D 灰盒验证（目标引擎：`Unity 6000.7.0f1` / URP 3D）
- **最后更新时间**：2026-12-18
- **当前分支**：`main`（`origin`: `https://github.com/67815674/project_Valkyrie.git`）

---

## 1. 阶段一里程碑总览

| 里程碑 | 状态 | 落地内容与关键文件 |
| :--- | :--- | :--- |
| **M0：工程初始化** | ✅ 已完成 | Unity `6000.7.0f1` 工程（`ValkyrieUnity/`）、`.asmdef` 分层隔离（`Valkyrie.Simulation` 零 UnityEngine 依赖）、`.gitignore`、NUnit Test Framework |
| **M1：纯 C# 核心模拟闭环** | ✅ 已完成 | 战术节点图与双点地图工厂（`GreyboxSector01MapFactory`，5v5 槽位与对称东翼屏障槽）、唯一能量条、5 原型机娘全员 5v5、空间伤害 + 近战 AoE 突进体系、Utility AI（含防误判集火、高台视野、风筝、智能屏障、防葫芦娃与安全撤退）、三层指令优先级与自动回弹、空投系统、16 项 EditMode 单测（`SimulationCoreTests.cs`） |
| **M2：一键 3D 灰盒白盒战场** | ✅ 已完成 | Editor 一键构建菜单 `Valkyrie -> Build & Open Greybox Sector 01 Scene`（`GreyboxSceneBuilder.cs`）、3D 灰盒场地（`GreyboxArenaRuntime.cs`）、胶囊体单位与朝向/血条表现（`UnitActorView.cs`）、弹道与近战斩击表现（`CombatVfxView.cs`） |
| **M3：OB 导播镜头与时间控制** | ✅ 已完成 | 45°–60° 斜俯视 OB 镜头、`Tab` 战术俯视切换（`OBCameraController.cs`）、战术暂停 / `0.5x` / `1x` / `1.5x` 变速（`GreyboxMatchRunner.cs`） |
| **M4：双层指令 HUD 与因果反馈** | ✅ 已完成 | 按 D-006 升级并瘦身为 **战前 5v5 战术板 + 精简局中 HUD + 局中战术暂停面板**：顶部双点/兵力/焦点/空投/主战术与 Buff 条 + 左下 5 张机娘情绪卡（能量+护盾+情绪条，满值一键/`1–5` 激励）+ 中下道具卡牌手牌区（点击/拖拽施放，自动 `0.4x` 缓速瞄准与 3D 预览圈）+ 右下战术暂停/紧急撤退/倍速 + 右上事件流、3D 光环/烟幕/头顶剧本角色与 10 人结算面板（`GreyboxHudController.cs`） |
| **M5：MVP 数值压测与复盘** | 🔄 进行中 | 已完成 D-006 玩法重塑（战前选人/阵营/阵型/分组/盯防/集火/1–2 起手卡 + 情绪值单按钮激励 + 道具卡牌与随机空投卡/Buff + `SquadPlaybookDirector` 诱敌包围/重点击杀 + 交叉火力倍率 + 战术暂停）；全 5 程序集离线编译 0 错误 0 警告、`SimulationCoreTests` **20/20** 全过，12 种子混合主战术压测攻防 **50%/50%**、均时 **`231.0s`**；待完成 Unity Editor 实机试玩手感复核及 Test Runner 回归确认 |

---

## 2. 当前进行中与下一步待办（Next Actions）

1. **[优先] D-006 新版局内循环的 Unity 实机试玩验证**
   - 在 Unity 中打开场景（或执行 `Valkyrie -> Build & Open Greybox Sector 01 Scene`）并进入 Play 模式。
   - 重点体验：**战前 5v5 战术板**（切阵营/选人/阵型预设/排位/分组/盯防/重点集火/自选 1–2 张起手卡）→ **局中情绪值积攒与满值一键/`1–5` 激励** → **道具卡牌点击或拖拽投放（含 `0.4x` 自动缓速与 3D 预览圈）** → **随机空投发卡/Buff** → **`Space` 战术暂停实时切换主战术（尤其是【诱敌包围】落位→诱敌→收口）与重点目标**。
2. **[待办] 根据实机试玩微调数值与卡牌手感**
   - 评估激励充能节奏（当前压测约每队 22 次/局）、4 张卡牌强度（尤其是烟幕阻断时长与 EMP 范围）、以及【诱敌包围】的落位/诱敌超时与视觉提示清晰度。
3. **[待办] Unity EditMode 测试回归确认**
   - 在本地打开 Unity 后，通过 Test Runner 跑一遍 `Valkyrie.Tests.EditMode`（已扩展至 20 项测试）确认零报错通过。

---

## 3. 关键变更与交接日志（最新置顶）

### 2026-12-18 — 局内玩法重塑：战前战术板 + 道具卡牌化 + 情绪值单按钮激励（D-006）
- **改动**：
  - **纯 C# 模拟层（`Valkyrie.Simulation`）**：
    - 新增 [TacticalCardSystem.cs](../ValkyrieUnity/Assets/_Project/Scripts/Simulation/Core/TacticalCardSystem.cs)（4 种规则卡牌：`应急屏障 / EMP干扰雷 / 烟幕阻断弹 / 应急能源包` 与 2 种空投 Buff：`全队过载 / 战区疾行`）。
    - 新增 [TacticalPlaybookSystem.cs](../ValkyrieUnity/Assets/_Project/Scripts/Simulation/AI/TacticalPlaybookSystem.cs)（`SquadPlaybookDirector`：驱动 `诱敌包围` 落位→诱敌→收口 3 阶段状态机与 `重点击杀` 同步斩首窗口，含超时保底与收口易伤）。
    - 在 `UnitModels.cs` / `CommandSystem.cs` / `TacticalGraph.cs` / `CombatAndAirdrop.cs` / `UtilityBrain.cs` / `SimWorld.cs` 中接入：情绪值（交火上升→缓冲→停滞衰减）与单一【激励】触发（按定位/状态自动附带护盾/脉冲/过载）、临时护盾吸收、阵型预设与前/中/后 3 排、A/B 战术分组与 5 种职责、重点集火与对位盯防（含阵亡/回修/低能自动兜底）、烟幕节点视线阻断、随机点位空投（发卡/满手牌溢流转化/团队 Buff）、交叉火力围殴倍率（2 人增伤减闪避，3+ 人破掩体），以及 Coach AI 保守用卡/激励逻辑。
    - 修复 `SimWorld.FindClosestNodeId` 忽略 Y 轴高度差导致地面单位近战误吸附高台节点的问题。
  - **Unity 3D 表现与 UI 层**：
    - `UnitActorView.cs` 新增 3D 悬浮情绪条/护盾条、金色激励光环、红色重点集火环与单体拾取触发器；`GreyboxArenaRuntime.cs` 新增烟幕球、空投光柱跟随随机节点与空闲屏障槽高亮；`CombatVfxView.cs` 新增波纹爆发、卡牌地面预览圈、伏击区提示圈与对位盯防连线；`OBCameraController.cs` 与 `GreyboxMatchRunner.cs` 支持战前预览、卡牌瞄准自动 `0.4x` 缓速、点选/拖拽施放与 `Space` 战术暂停。
    - 重构 `GreyboxHudController.cs`：新增战前 5v5 战术板（含阵营/选人/阵型/分组/盯防/集火/自选 1–2 起手卡）、局中战术暂停面板（修改即时生效），并将局中 HUD 瘦身为 5 张机娘情绪卡 + 4 槽道具手牌区 + 右下暂停/撤退/倍速。
  - **验证**：新增 4 项 EditMode 单测（`SimulationCoreTests.cs` 共 20 项）；离线用 Unity 6 Roslyn（C# 9.0）编译全部 5 个程序集 **0 错误 0 警告**，**20/20** 单测通过，12 种子 5v5 混合主战术无头压测攻防 **6/6（50%/50%）**、均时 **`231.0s`**。
  - **文档同步**：已同步更新 [GDD.md](GDD.md)（升级至 v1.2）、[STAGE1_ARCHITECTURE.md](STAGE1_ARCHITECTURE.md)、[AGENTS.md](../AGENTS.md)、[README.md](../README.md) 与 [DECISIONS.md](DECISIONS.md)（D-006），确保全仓文档与最新 5v5 / 卡牌 / 情绪激励 / 战术导演实现完全一致。
- **关联决策**：[DECISIONS.md#D-006](DECISIONS.md)
- **状态**：工作区已提交并推送至 `origin/main`；下次接入可在 Unity Editor 中直接进入 Play 模式试玩新版循环并复跑 Test Runner（`Valkyrie.Tests.EditMode`）。

### 2026-12-16 — 完整 5v5 战斗规模升级与核心战斗逻辑深度优化（D-005）
- **改动**：
  - 将默认对局全面升级为 **5v5**（五大原型机娘全员上场，兵力 `30`，HUD 底部 5 卡 + `1–5` 快捷键，扩充地图掩体槽并补全东翼屏障槽 `BarrierFlankEast`）。
  - 深度优化 `Valkyrie.Simulation` 战斗与 AI 逻辑（位掩码去重集火、近战障碍/高差阻断与 AoE 溅射、游击背后落点、高台越障视野、无敌驻点评分、后排 CD 期风筝、护排软集火、防葫芦娃分批送头、智能指挥屏障、撤退脱离闪避、软单位分离、占点递减/衰减与 5v5 教练 AI），扩充 `SimulationCoreTests.cs` 至 16 项单测。
  - 在离线 C# 9.0 环境下完成编译（0 警告）、16/16 单测验证与 20 种子 5v5 平衡压测（攻防胜率 `30% / 70%`，均时 `270.7s`，五原型均伤分布健康）。
- **关联决策**：[DECISIONS.md#D-005](DECISIONS.md#d-005%E5%AE%8C%E6%95%B4-5v5-%E6%88%98%E6%96%97%E8%A7%84%E6%A8%A1%E5%8D%87%E7%BA%A7%E4%B8%8E%E6%A0%B8%E5%BF%83%E6%88%98%E6%96%97%E9%80%BB%E8%BE%91%E6%B7%B1%E5%BA%A6%E4%BC%98%E5%8C%96)
- **状态**：工作区干净，已提交并推送至 `origin/main`；下次接入可在 Unity 中直接进入 Play 模式验看 5v5 实机表现并推进赛前选人 UI。

### 2026-12-16 — 建立多设备协作与进度共享规范
- **改动**：新增 `docs/PROGRESS.md`，在 `AGENTS.md` 增加跨设备进度读写与交接约束，在 `README.md` 补充多设备同步与启动指引。
- **状态**：已提交推送（`5ae8345`）。

### 2026-12-16 — D-004 首轮灰盒试玩细调与仓库初始化提交（`7e5f739`）
- **改动**：完成阶段一 M0–M4 整体代码落地及 D-004 细调（放缓远程节奏、补全近战突进与挥砍、新增喷射闪避与避险撤退寻路），补充对应 EditMode 单测至 10 项并推送初始提交。
- **关联决策**：[DECISIONS.md#D-004](DECISIONS.md)
