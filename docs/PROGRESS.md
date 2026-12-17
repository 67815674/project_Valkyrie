# Project Valkyrie — 多设备共享项目进度看板

> 本文件作为 **Antigravity 多设备协作的共享进度锚点**，随 Git 仓库同步。  
> 规则约束见 [AGENTS.md](../AGENTS.md)，设计细调见 [DECISIONS.md](DECISIONS.md)，基线策划见 [GDD.md](GDD.md)，阶段一架构见 [STAGE1_ARCHITECTURE.md](STAGE1_ARCHITECTURE.md)。

- **当前开发阶段**：阶段一 — Unity 3D 灰盒验证（目标引擎：`Unity 6000.7.0f1` / URP 3D）
- **最后更新时间**：2026-12-16
- **当前分支**：`main`（`origin`: `https://github.com/67815674/project_Valkyrie.git`）

---

## 1. 阶段一里程碑总览

| 里程碑 | 状态 | 落地内容与关键文件 |
| :--- | :--- | :--- |
| **M0：工程初始化** | ✅ 已完成 | Unity `6000.7.0f1` 工程（`ValkyrieUnity/`）、`.asmdef` 分层隔离（`Valkyrie.Simulation` 零 UnityEngine 依赖）、`.gitignore`、NUnit Test Framework |
| **M1：纯 C# 核心模拟闭环** | ✅ 已完成 | 战术节点图与双点地图工厂（`GreyboxSector01MapFactory`，5v5 槽位与对称东翼屏障槽）、唯一能量条、5 原型机娘全员 5v5、空间伤害 + 近战 AoE 突进体系、Utility AI（含防误判集火、高台视野、风筝、智能屏障、防葫芦娃与安全撤退）、三层指令优先级与自动回弹、空投系统、16 项 EditMode 单测（`SimulationCoreTests.cs`） |
| **M2：一键 3D 灰盒白盒战场** | ✅ 已完成 | Editor 一键构建菜单 `Valkyrie -> Build & Open Greybox Sector 01 Scene`（`GreyboxSceneBuilder.cs`）、3D 灰盒场地（`GreyboxArenaRuntime.cs`）、胶囊体单位与朝向/血条表现（`UnitActorView.cs`）、弹道与近战斩击表现（`CombatVfxView.cs`） |
| **M3：OB 导播镜头与时间控制** | ✅ 已完成 | 45°–60° 斜俯视 OB 镜头、`Tab` 战术俯视切换（`OBCameraController.cs`）、战术暂停 / `0.5x` / `1x` / `1.5x` 变速（`GreyboxMatchRunner.cs`） |
| **M4：双层指令 HUD 与因果反馈** | ✅ 已完成 | 顶部双点/兵力/战略焦点/空投按钮 + 左下 5 折叠机娘卡（快捷键 1–5 弹出 4 选 1 态）+ 右下协同方针/4 档节奏/部署槽/变速 + 右上事件流、头顶 AI 归因气泡与 10 人赛后结算面板（`GreyboxHudController.cs`） |
| **M5：MVP 数值压测与复盘** | 🔄 进行中 | 已完成 D-004 实机手感细调与 D-005 完整 5v5 升级 + 战斗逻辑深度优化（离线 16/16 单测全过，20 种子 5v5 压测胜率 30%/70%、均时 270.7s）；待完成 Unity Editor 5v5 实机复核、赛前 5v5 选人/阵营切换及 Test Runner 回归确认 |

---

## 2. 当前进行中与下一步待办（Next Actions）

1. **[优先] D-005 5v5 升级后的 Unity 实机试玩验证**
   - 在 Unity 中运行 `Valkyrie -> Build & Open Greybox Sector 01 Scene` 并进入 Play 模式。
   - 重点观察：5v5 满编团战可读性与单位软分离观感、底部 5 张机娘卡（快捷键 `1–5`）交互、强袭 AoE 突进斩与游击绕背、指挥官屏障智能放置、低能脱离喷射闪避与安全回补。
2. **[待办] M5 赛前 5v5 自由配队与阵营切换**
   - 为 5 名原型机娘提供赛前 5v5 选人（支持镜像或非对称自由叠配）/ 进攻方与防守方切换入口，便于对比不同流派阵容搭配。
3. **[待办] Unity EditMode 测试回归确认**
   - 在本地打开 Unity 后，通过 Test Runner 跑一遍 `Valkyrie.Tests.EditMode`（已扩展至 16 项测试）及 `Valkyrie -> Run Headless 180s Balance Report`，确认零报错通过。

---

## 3. 关键变更与交接日志（最新置顶）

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
