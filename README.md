# Project Valkyrie

基于 **Unity 3D** 开发的机娘题材 / 电竞模拟经营 / 半即时战术指挥游戏。

## 核心文档与协作规则

- 协作与优先级约束：[AGENTS.md](AGENTS.md)（编码以策划案为基线，后续对话细调具有最高优先级）
- 多设备共享进度看板：[docs/PROGRESS.md](docs/PROGRESS.md)（里程碑状态、下一步待办与跨设备交接日志）
- 设计细调与决策日志：[docs/DECISIONS.md](docs/DECISIONS.md)
- 核心战斗系统策划案（GDD v1.2）：[docs/GDD.md](docs/GDD.md)
- 阶段一 3D 灰盒技术架构：[docs/STAGE1_ARCHITECTURE.md](docs/STAGE1_ARCHITECTURE.md)

## 当前开发阶段

**阶段一：Unity 3D 灰盒验证**（目标引擎：`Unity 6000.7.0f1`）

- 搭建 1 张双点战区白盒地图（高低台、咽喉口、侧翼通道、维修点、空投区、掩体槽位、障碍生成槽）与 5 名原型机娘（5v5 满编上场）。
- 严格遵循“纯 C# 模拟核心（`Valkyrie.Simulation`）+ Unity 3D 表现层（`Valkyrie.UnityBridge`）”分离架构。
- 验证唯一能量条 × 情绪值单按钮激励、道具卡牌化与随机空投（发卡/团队 Buff）、战前 5v5 阵型/分组/盯防/集火、小队战术导演（诱敌包围/重点击杀）、战术暂停与 OB 导播镜头。

## 多设备同步与快速启动

1. **拉取代码**：
   - 首次接入：`git clone https://github.com/67815674/project_Valkyrie.git`
   - 日常切换设备前先拉取：`git pull`
2. **Unity 运行**：
   - 使用 Unity Hub（版本 **`6000.7.0f1`**）打开 `ValkyrieUnity/` 目录。
   - 点击顶部菜单 **`Valkyrie -> Build & Open Greybox Sector 01 Scene`** 一键构建场景后按 **Play**（开局自动进入战前 5v5 战术板，可调整阵营/阵容/阵型/分组/盯防/集火与 1–2 张起手道具卡后开战；局中 `1–5` 满情绪激励，点击或拖拽卡牌释放，`Space` 战术暂停，`Tab` 全息战术层）。
   - 可运行 **`Valkyrie -> Run Headless 180s Balance Report`** 或 Test Runner（`Valkyrie.Tests.EditMode`）进行纯逻辑验证。
3. **Antigravity 跨设备接力**：
   - 在新设备用 Antigravity 打开项目根目录后，直接输入 **“读取当前进度并继续”**，AI 会按 [AGENTS.md](AGENTS.md) 自动读取 [docs/PROGRESS.md](docs/PROGRESS.md) 与 [docs/DECISIONS.md](docs/DECISIONS.md) 续接上下文。
   - 准备切换设备前，输入 **“更新进度并提交推送”** 即可同步给其他设备。
