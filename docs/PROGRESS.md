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
| **M1：纯 C# 核心模拟闭环** | ✅ 已完成 | 战术节点图与双点地图工厂（`GreyboxSector01MapFactory`）、唯一能量条、5 原型机娘、空间伤害 + 近战突进体系、Utility AI（含喷射闪避与安全撤退）、三层指令优先级与自动回弹、空投系统、10 项 EditMode 单测（`SimulationCoreTests.cs`） |
| **M2：一键 3D 灰盒白盒战场** | ✅ 已完成 | Editor 一键构建菜单 `Valkyrie -> Build & Open Greybox Sector 01 Scene`（`GreyboxSceneBuilder.cs`）、3D 灰盒场地（`GreyboxArenaRuntime.cs`）、胶囊体单位与朝向/血条表现（`UnitActorView.cs`）、弹道与近战斩击表现（`CombatVfxView.cs`） |
| **M3：OB 导播镜头与时间控制** | ✅ 已完成 | 45°–60° 斜俯视 OB 镜头、`Tab` 战术俯视切换（`OBCameraController.cs`）、战术暂停 / `0.5x` / `1x` / `1.5x` 变速（`GreyboxMatchRunner.cs`） |
| **M4：双层指令 HUD 与因果反馈** | ✅ 已完成 | 顶部双点/兵力/战略焦点/空投按钮 + 左下 4 折叠机娘卡（快捷键 1–4 弹出 4 选 1 态）+ 右下协同方针/4 档节奏/部署槽/变速 + 右上事件流、头顶 AI 归因气泡与赛后结算面板（`GreyboxHudController.cs`） |
| **M5：MVP 数值压测与复盘** | 🔄 进行中 | 已完成 D-004 首轮实机手感细调、Inspector 热调参数与 `Valkyrie -> Run Headless 180s Balance Report`；待完成二轮实机手感验证、赛前 4v4 选人/阵营切换及 GDD §8.2 四项指标压测 |

---

## 2. 当前进行中与下一步待办（Next Actions）

1. **[优先] D-004 细调后的实机二轮试玩验证**
   - 在 Unity 中运行 `Valkyrie -> Build & Open Greybox Sector 01 Scene` 并进入 Play 模式。
   - 重点观察：团战单波时长是否落入 `15–30s`、近战突进/斩击与远程风筝可读性、侧向喷射闪避（Jet-Dodge）观感、低能单位是否能稳定绕开火力撤回维修点回补。
2. **[优先] GDD §8.2 四项核心数值区间压测**
   - 利用 `Valkyrie -> Run Headless 180s Balance Report`（及后续可扩展的多随机种子批量压测）验证：单波交火时长、进攻方保票 vs 抢点博弈、能量警戒线与维修回报、指挥控场频率与部署槽节奏。
3. **[待办] M5 赛前 4v4 自由配队与阵营切换**
   - 为 5 名原型机娘提供赛前 4v4 选人 / 进攻方与防守方切换入口，便于对比不同阵容搭配。
4. **[待办] Unity EditMode 测试回归确认**
   - 在新设备打开 Unity 后，通过 Test Runner 跑一遍 `Valkyrie.Tests.EditMode`（共 10 项测试），确认零报错通过。

---

## 3. 关键变更与交接日志（最新置顶）

### 2026-12-16 — 建立多设备协作与进度共享规范
- **改动**：新增 `docs/PROGRESS.md`，在 `AGENTS.md` 增加跨设备进度读写与交接约束，在 `README.md` 补充多设备同步与启动指引。
- **状态**：工作区干净，已推送至 `origin/main`。
- **下次接入建议**：在新设备 `git pull` 后，打开 `ValkyrieUnity` 执行 `Valkyrie -> Build & Open Greybox Sector 01 Scene`，直接推进上文第 1、2 项验证。

### 2026-12-16 — D-004 首轮灰盒试玩细调与仓库初始化提交（`7e5f739`）
- **改动**：完成阶段一 M0–M4 整体代码落地及 D-004 细调（放缓远程节奏、补全近战突进与挥砍、新增喷射闪避与避险撤退寻路），补充对应 EditMode 单测至 10 项并推送初始提交。
- **关联决策**：[DECISIONS.md#D-004](DECISIONS.md)
