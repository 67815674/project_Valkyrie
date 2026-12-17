using System;

namespace Valkyrie.Simulation.Core
{
    public enum TacticalCardType
    {
        None = 0,
        EmergencyBarrier = 1, // 应急屏障：咽喉/侧翼升墙切割敌阵或断退路
        EmpGrenade = 2,       // EMP 干扰雷：范围削能、打断架设与技能、挂破甲
        SmokeScreen = 3,      // 烟幕阻断弹：遮断节点远程视线
        EnergyBattery = 4     // 应急能源包：单体回能 + 护盾 + 情绪
    }

    public enum CardTargetMode
    {
        BarrierSlot = 0,
        AreaOrNode = 1,
        Node = 2,
        FriendlyUnit = 3
    }

    public enum TeamBuffType
    {
        None = 0,
        TeamOverload = 1,     // 全队过载：技能低耗 + 输出提升
        BattlefieldHaste = 2  // 战区疾行：移速 + 情绪获取提升
    }

    public sealed class TacticalCardSpec
    {
        public TacticalCardType Type;
        public string Name;
        public string ShortTag;
        public string Description;
        public CardTargetMode TargetMode;
        public float PreviewRadius;
        public float ColorR;
        public float ColorG;
        public float ColorB;
    }

    public struct TacticalCardInstance
    {
        public int InstanceId;
        public TacticalCardType Type;
    }

    public static class TacticalCardCatalog
    {
        private static readonly TacticalCardSpec[] AllSpecs =
        {
            new TacticalCardSpec
            {
                Type = TacticalCardType.EmergencyBarrier,
                Name = "应急屏障",
                ShortTag = "屏障槽",
                Description = "在空闲屏障槽升起能量墙，切割敌阵或封锁退路",
                TargetMode = CardTargetMode.BarrierSlot,
                PreviewRadius = 4.2f,
                ColorR = 0.25f, ColorG = 0.72f, ColorB = 1.0f
            },
            new TacticalCardSpec
            {
                Type = TacticalCardType.EmpGrenade,
                Name = "EMP干扰雷",
                ShortTag = "范围",
                Description = "范围内敌军削能、打断架设与技能沉默并破甲",
                TargetMode = CardTargetMode.AreaOrNode,
                PreviewRadius = 13.5f,
                ColorR = 0.74f, ColorG = 0.42f, ColorB = 1.0f
            },
            new TacticalCardSpec
            {
                Type = TacticalCardType.SmokeScreen,
                Name = "烟幕阻断弹",
                ShortTag = "节点",
                Description = "在目标节点展开烟幕，遮断进出及穿越的远程视线",
                TargetMode = CardTargetMode.Node,
                PreviewRadius = 7.5f,
                ColorR = 0.62f, ColorG = 0.72f, ColorB = 0.78f
            },
            new TacticalCardSpec
            {
                Type = TacticalCardType.EnergyBattery,
                Name = "应急能源包",
                ShortTag = "友军",
                Description = "为一名友军回复大量能量、附加护盾并提升情绪",
                TargetMode = CardTargetMode.FriendlyUnit,
                PreviewRadius = 4.0f,
                ColorR = 0.22f, ColorG = 0.88f, ColorB = 0.48f
            }
        };

        public static TacticalCardSpec[] GetAll() => AllSpecs;

        public static TacticalCardSpec Get(TacticalCardType type)
        {
            for (int i = 0; i < AllSpecs.Length; i++)
            {
                if (AllSpecs[i].Type == type) return AllSpecs[i];
            }
            return null;
        }

        public static string GetCardName(TacticalCardType type)
        {
            var spec = Get(type);
            return spec != null ? spec.Name : "无";
        }

        public static string GetBuffName(TeamBuffType buff)
        {
            switch (buff)
            {
                case TeamBuffType.TeamOverload: return "全队过载";
                case TeamBuffType.BattlefieldHaste: return "战区疾行";
                default: return "无";
            }
        }

        public static TacticalCardType RollRandomCard(DeterministicRng rng)
        {
            return (TacticalCardType)rng.NextInt(1, 5);
        }

        public static TeamBuffType RollRandomBuff(DeterministicRng rng)
        {
            return (TeamBuffType)rng.NextInt(1, 3);
        }
    }
}
