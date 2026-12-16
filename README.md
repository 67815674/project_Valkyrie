# Project Valkyrie

基于 **Unity 3D** 开发的机娘题材 / 电竞模拟经营 / 半即时战术指挥游戏。

## 核心文档与协作规则

- 协作与优先级约束：[AGENTS.md](AGENTS.md)（编码以策划案为基线，后续对话细调具有最高优先级）
- 设计细调与决策日志：[docs/DECISIONS.md](docs/DECISIONS.md)
- 核心战斗系统策划案（GDD v1.1）：[docs/GDD.md](docs/GDD.md)
- 阶段一 3D 灰盒技术架构：[docs/STAGE1_ARCHITECTURE.md](docs/STAGE1_ARCHITECTURE.md)

## 当前开发阶段

**阶段一：Unity 3D 灰盒验证**（目标引擎：`Unity 6000.7.0f1`）

- 搭建 1 张双点战区白盒地图（高低台、咽喉口、侧翼通道、维修点、空投区、掩体槽位、障碍生成槽）与 5 名原型机娘（4v4 上场）。
- 严格遵循“纯 C# 模拟核心（`Valkyrie.Simulation`）+ Unity 3D 表现层（`Valkyrie.UnityBridge`）”分离架构。
- 验证唯一能量条博弈、Utility AI、双层正交纯战术指令、OB 导播镜头与 GDD §8.2 四大核心数值区间。
