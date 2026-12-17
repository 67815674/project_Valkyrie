using System.Collections.Generic;
using Valkyrie.Simulation.Core;

namespace Valkyrie.Simulation.Units
{
    /// <summary>
    /// Role design direction tags ONLY (non-binding per GDD §4.1; never used for hardcoded rock-paper-scissors multipliers).
    /// </summary>
    public enum DesignDirection
    {
        Assault = 0,     // 强袭
        Skirmisher = 1,  // 游击
        Bastion = 2,     // 堡垒
        Support = 3,     // 支援
        Commander = 4    // 指挥
    }

    public enum PersonalityTag
    {
        Steady = 0,      // 沉稳型
        Aggressive = 1,  // 好战型
        Calm = 2,        // 冷静型
        Cautious = 3     // 谨慎型
    }

    public enum StanceSlot
    {
        FrontlineTask = 0,   // 指令 1：正面任务（通用）
        ConserveEnergy = 1,  // 指令 2：保能拉扯（通用）
        SpecialA = 2,        // 指令 3：特色战术 A（专属）
        SpecialB = 3         // 指令 4：特色战术 B（专属）
    }

    public enum SkillKind
    {
        AssaultBurstDash = 0,       // 强袭：喷射贴身突进 + 广域脉冲斩击（高跟踪克制闪避）
        SkirmisherDisruptLeap = 1,  // 游击：高速跃迁贴脸斩击 + 打断远程瞄准
        BastionSiegeToggle = 2,     // 堡垒：架设重火力姿态（正面高减伤+压制火力）
        SupportArmorPierceShot = 3, // 支援：超视距穿甲狙击 + 破甲视野标定
        CommanderEnergyBarrier = 4, // 指挥：咽喉能量屏障（低耗高频、场上上限、可拆解）
        CommanderTacticalPulse = 5  // 指挥：团队协同增幅/加速脉冲（低耗高频）
    }

    public enum AirdropItemType
    {
        None = 0,
        EnergyBattery = 1, // 高纯度能源电池
        OverdriveCore = 2, // 过载核心（短时技能零耗能）
        EmpGrenade = 3,    // EMP 干扰雷（削能+短暂封锁技能）
        TacticalDrone = 4  // 便携式战术装置（单向掩体/侦察增益）
    }

    public enum FormationRow
    {
        Front = 0, // 前排
        Mid = 1,   // 中排
        Back = 2   // 后排
    }

    public enum FormationPreset
    {
        Balanced = 0,       // 均衡
        Spearhead = 1,      // 锋矢 (1-2-2)
        BastionWall = 2,    // 铁桶 (2-2-1)
        CrescentPocket = 3  // 口袋 (2-1-2)
    }

    public enum GroupRole
    {
        FrontlinePressure = 0, // 正面施压
        LureBait = 1,          // 诱敌拉扯
        FlankAmbush = 2,       // 侧翼伏击
        GuardCore = 3,         // 护核防守
        ObjectiveRoam = 4      // 抢点游走
    }

    public enum MainTactic
    {
        BalancedSkirmish = 0,     // 常规拉锯
        LureAndAmbush = 1,        // 诱敌包围
        FocusedAssassination = 2  // 重点击杀
    }

    public enum PlaybookRole
    {
        None = 0,
        Bait = 1,     // 诱饵
        Flanker = 2,  // 伏兵
        Assassin = 3  // 斩首
    }

    public sealed class StanceSpec
    {
        public StanceSlot Slot;
        public string Name;
        public string ShortCode;
        public string Description;
        public bool IsDetached;
        public float CautionOffset;
        public float AirdropBias;
        public float FlankBacklineBias;
        public float HighGroundBias;
        public float ChokeHoldBias;
        public float ProtectAllyBias;
        public float BarrierBias;
        public float BurstAggressionBias;
        public float MeleeBias;
        public float CapturePointBias;
    }

    public sealed class SkillSpec
    {
        public SkillKind Kind;
        public string Name;
        public float EnergyCost;
        public float Cooldown;
        public float Range;
        public float Power;
        public float Duration;
        public float Radius;
        public int MaxActiveDeployables;
        public float DeployableHp;
    }

    public sealed class UnitSpec
    {
        public string SpecId;
        public string CodeName;
        public string DisplayName;
        public DesignDirection Direction;
        public PersonalityTag DefaultPersonality;

        // Ranged weapon stats (tuned for healthy 15-30s skirmish cadence per D-004)
        public float BaseFirepower;
        public float FireInterval;
        public float OptimalRange;
        public float MaxRange;
        public float MoveSpeed;

        // Melee weapon stats (D-004: dedicated close-quarters slash combat)
        public bool HasMeleeAttack;
        public bool PrefersMeleeEngagement;
        public float MeleeRange;
        public float MeleePower;
        public float MeleeInterval;
        public float MeleeTracking;
        public float MeleeArmorPen;
        public float MeleeDisruptDuration;

        // Mechanic-driven counter parameters (GDD §4.2 & §6.2)
        public float MobilityEvasion;
        public float TrackingAccuracy;
        public float ArmorMitigation;
        public float ArmorPenetration;
        public float PrimaryAttackEnergyCost;
        public bool CanLeapHighGround;
        public bool CanCarryAirdrop;
        public float ColorR;
        public float ColorG;
        public float ColorB;

        public StanceSpec[] Stances;
        public SkillSpec[] Skills;

        public StanceSpec GetStance(StanceSlot slot) => Stances[(int)slot];
    }

    public sealed class UnitMatchStats
    {
        public float EffectiveDamageDealt;
        public float EnergySpentOnSkills;
        public int MeleeHitsLanded;
        public int DodgesPerformed;
        public int EjectionsCaused;
        public int TimesEjected;
        public int AirdropsSecured;
        public int SuccessfulRetreats;
        public float CaptureSeconds;
        public int TimesInspired;
    }

    public sealed class UnitState
    {
        public int UnitId;
        public int SquadIndex;
        public TeamSide Team;
        public UnitSpec Spec;
        public PersonalityTag Personality;

        // Single Energy Bar (0..100)
        public float Energy;
        public float MaxEnergy;
        public float EffectiveCautionThreshold;

        // Emotion gauge (0..100) & single-button Inspire + temporary Shield (D-006)
        public float Emotion;
        public bool EmotionReadyNotified;
        public float LastCombatActivityTime = -99f;
        public float InspiredTimer;
        public float Shield;
        public float ShieldTimer;
        public float AmbushExposedTimer;
        public int LastCrossfireTierNotified;

        // Pre-match / Tactical Pause formation, group & playbook role (D-006)
        public FormationRow FormationRow = FormationRow.Mid;
        public int TacticalGroupId; // 0 = Group A (主力组), 1 = Group B (机动组)
        public PlaybookRole ActivePlaybookRole = PlaybookRole.None;
        public bool SuppressFireForAmbush;

        public bool IsAlive;
        public float RespawnTimer;
        public float LastDamagedTime = -99f;
        public float RecentDamageTaken;      // Decaying 2.5s incoming burst tracker (D-004)
        public ulong RecentAttackerMask;     // Distinct attacker unit bitmask (D-005)
        public int IncomingAttackersCount;
        public bool NeedImmediateRethink;

        // Spatial / Tactical Node & Dynamic Combat Movement state
        public int CurrentNodeId;
        public int DestinationNodeId;
        public int NextStepNodeId;
        public int AssignedSlotId = -1;
        public SimVec3 Position;
        public SimVec3 MoveStartPos;
        public SimVec3 MoveTargetPos;
        public SimVec3 Forward = SimVec3.Forward;
        public bool IsMoving;
        public bool IsLeaping;
        public bool IsClosingForMelee;
        public bool IsRetreating;
        public float MoveElapsed;
        public float MoveDuration;
        public float StrafePhase;

        // Active Jet-Dodge / Evasion state (D-004)
        public float DodgeCooldown;
        public float DodgeEvasionTimer;
        public float LastMeleeSlashTime = -99f;

        // Command & Stance state
        public StanceSlot ActiveStance = StanceSlot.FrontlineTask;
        public float StanceSwitchCooldown;
        public bool IsOperatingIndependently;
        public bool HoldRearguardOverride;

        // Combat & Status timers
        public float AttackCooldown;
        public float MeleeCooldown;
        public float[] SkillCooldowns;
        public bool IsSieged;
        public float SiegeTimer;
        public float SiegeNoTargetTimer;
        public float OverdriveTimer;
        public float EmpSilencedTimer;
        public float DisruptedAimTimer;
        public float ArmorBreakMarkTimer;
        public float TacticalPulseBuffTimer;
        public float DroneBuffTimer;
        public AirdropItemType CarriedAirdrop = AirdropItemType.None;
        public bool WasRetreatingToRepair;

        // AI hysteresis memory
        public int LastActionKind;
        public int LastActionTargetId;
        public int CurrentTargetUnitId = -1;
        public int MeleeTargetUnitId = -1;
        public string CurrentActionLabel = "待命";

        public readonly UnitMatchStats Stats = new UnitMatchStats();

        public float EnergyPercent => MaxEnergy > 0f ? (Energy / MaxEnergy) * 100f : 0f;
        public bool IsBelowCaution => EnergyPercent < EffectiveCautionThreshold;
        public bool IsInCombat(float now) => (now - LastDamagedTime) < 4.5f;
        public bool IsActivelyFighting(float now, float grace = 3.5f) => (now - LastCombatActivityTime) < grace || (now - LastDamagedTime) < grace;
        public bool IsDodging => DodgeEvasionTimer > 0f;
        public bool IsInspired => InspiredTimer > 0f;
        public bool IsEmotionFull => Emotion >= 99.9f;

        public StanceSpec GetActiveStanceSpec() => Spec.GetStance(ActiveStance);

        public bool CanCastSkill(int skillIndex, float energyCost, float costMultiplier = 1f)
        {
            if (!IsAlive || EmpSilencedTimer > 0f) return false;
            if (skillIndex < 0 || skillIndex >= SkillCooldowns.Length) return false;
            if (SkillCooldowns[skillIndex] > 0f) return false;
            if (OverdriveTimer > 0f) return true;
            float effectiveCost = energyCost * costMultiplier;
            return Energy > effectiveCost + 6f;
        }
    }

    /// <summary>
    /// Creates the 5 canonical MVP greybox prototype Valkyries (GDD §4.2, §8.2 & Decision D-004).
    /// Ranged DPS is paced so teamfights last 15-30s; Assault & Skirmisher excel by closing into Melee range.
    /// </summary>
    public static class PrototypeRosterFactory
    {
        private static StanceSpec CommonFrontline() => new StanceSpec
        {
            Slot = StanceSlot.FrontlineTask,
            Name = "正面任务",
            ShortCode = "正面",
            Description = "严格跟随当前全局战略焦点与协同方针执行攻防交火"
        };

        private static StanceSpec CommonConserve() => new StanceSpec
        {
            Slot = StanceSlot.ConserveEnergy,
            Name = "保能拉扯",
            ShortCode = "保能",
            Description = "大幅拉高个人能量警戒线，主动规避集火，低能提前撤回维修点保票",
            CautionOffset = 20f,
            BurstAggressionBias = -14f,
            MeleeBias = -18f
        };

        public static UnitSpec CreateAssault() => new UnitSpec
        {
            SpecId = "valk_assault",
            CodeName = "Valk-01",
            DisplayName = "突袭刃",
            Direction = DesignDirection.Assault,
            DefaultPersonality = PersonalityTag.Aggressive,
            // Modest ranged poke; devastating high-tracking close melee brawler
            BaseFirepower = 5.4f,
            FireInterval = 1.0f,
            OptimalRange = 14f,
            MaxRange = 23f,
            MoveSpeed = 8.4f,
            HasMeleeAttack = true,
            PrefersMeleeEngagement = true,
            MeleeRange = 4.6f,
            MeleePower = 7.8f,
            MeleeInterval = 0.95f,
            MeleeTracking = 0.96f,  // Sweeping slashes shred evasive Skirmishers
            MeleeArmorPen = 0.20f,  // Still countered head-on by heavy Bastion armor
            MobilityEvasion = 0.18f,
            TrackingAccuracy = 0.88f,
            ArmorMitigation = 0.25f,
            ArmorPenetration = 0.15f,
            PrimaryAttackEnergyCost = 0f,
            CanLeapHighGround = false,
            CanCarryAirdrop = false,
            ColorR = 0.95f, ColorG = 0.32f, ColorB = 0.28f,
            Stances = new[]
            {
                CommonFrontline(),
                CommonConserve(),
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialA,
                    Name = "强突破口",
                    ShortCode = "强突",
                    Description = "高频喷射贴身近战，压低警戒线切入敌阵打爆发",
                    CautionOffset = -6f,
                    BurstAggressionBias = 20f,
                    MeleeBias = 32f
                },
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialB,
                    Name = "反游击护航",
                    ShortCode = "护航",
                    Description = "贴身拦截敌方突进游击单位，保护己方后排脆皮",
                    ProtectAllyBias = 24f,
                    BurstAggressionBias = 10f,
                    MeleeBias = 24f
                }
            },
            Skills = new[]
            {
                new SkillSpec
                {
                    Kind = SkillKind.AssaultBurstDash,
                    Name = "脉冲斩击突进",
                    EnergyCost = 14f,
                    Cooldown = 8.0f,
                    Range = 19f,
                    Power = 14.5f,
                    Radius = 5.5f
                }
            }
        };

        public static UnitSpec CreateSkirmisher() => new UnitSpec
        {
            SpecId = "valk_skirmisher",
            CodeName = "Valk-02",
            DisplayName = "苍隼",
            Direction = DesignDirection.Skirmisher,
            DefaultPersonality = PersonalityTag.Calm,
            // Light ranged harassment; agile flanker with aim-disrupting close-quarters blades
            BaseFirepower = 4.4f,
            FireInterval = 0.88f,
            OptimalRange = 13f,
            MaxRange = 22f,
            MoveSpeed = 11.2f,
            HasMeleeAttack = true,
            PrefersMeleeEngagement = true,
            MeleeRange = 4.2f,
            MeleePower = 5.6f,
            MeleeInterval = 0.90f,
            MeleeTracking = 0.84f,
            MeleeArmorPen = 0.14f,
            MeleeDisruptDuration = 2.4f, // Melee strikes disrupt ranged Support/Commander aiming
            MobilityEvasion = 0.44f,
            TrackingAccuracy = 0.58f,
            ArmorMitigation = 0.08f,
            ArmorPenetration = 0.10f,
            PrimaryAttackEnergyCost = 0f,
            CanLeapHighGround = true,
            CanCarryAirdrop = true,
            ColorR = 0.22f, ColorG = 0.86f, ColorB = 0.78f,
            Stances = new[]
            {
                CommonFrontline(),
                CommonConserve(),
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialA,
                    Name = "空投专抢",
                    ShortCode = "抢投",
                    Description = "独立脱队行动：优先抢夺空投并高速运送回援前线残能主力",
                    IsDetached = true,
                    AirdropBias = 45f,
                    MeleeBias = 10f
                },
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialB,
                    Name = "后排猎杀",
                    ShortCode = "猎杀",
                    Description = "独立脱队行动：经侧翼/高台切入敌方后排近身猎杀支援与指挥",
                    IsDetached = true,
                    FlankBacklineBias = 42f,
                    BurstAggressionBias = 14f,
                    MeleeBias = 34f
                }
            },
            Skills = new[]
            {
                new SkillSpec
                {
                    Kind = SkillKind.SkirmisherDisruptLeap,
                    Name = "贴脸干扰斩",
                    EnergyCost = 12f,
                    Cooldown = 8.5f,
                    Range = 22f,
                    Power = 10.5f,
                    Duration = 3.5f
                }
            }
        };

        public static UnitSpec CreateBastion() => new UnitSpec
        {
            SpecId = "valk_bastion",
            CodeName = "Valk-03",
            DisplayName = "铁壁",
            Direction = DesignDirection.Bastion,
            DefaultPersonality = PersonalityTag.Steady,
            BaseFirepower = 8.6f,
            FireInterval = 1.22f,
            OptimalRange = 24f,
            MaxRange = 33f,
            MoveSpeed = 5.4f,
            // Defensive heavy shield bash if melee units step into close quarters
            HasMeleeAttack = true,
            PrefersMeleeEngagement = false,
            MeleeRange = 4.0f,
            MeleePower = 7.4f,
            MeleeInterval = 1.35f,
            MeleeTracking = 0.78f,
            MeleeArmorPen = 0.25f,
            MobilityEvasion = 0.04f,
            TrackingAccuracy = 0.52f,
            ArmorMitigation = 0.42f,
            ArmorPenetration = 0.25f,
            PrimaryAttackEnergyCost = 0f,
            CanLeapHighGround = false,
            CanCarryAirdrop = false,
            ColorR = 0.96f, ColorG = 0.68f, ColorB = 0.18f,
            Stances = new[]
            {
                CommonFrontline(),
                CommonConserve(),
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialA,
                    Name = "咽喉架设",
                    ShortCode = "架设",
                    Description = "优先卡住咽喉口开启重火力架设姿态，正面封锁敌方突进",
                    ChokeHoldBias = 34f,
                    CautionOffset = -4f
                },
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialB,
                    Name = "据点钉子",
                    ShortCode = "固守",
                    Description = "深入目标据点依托掩体稳守进度，承担正面火力",
                    CautionOffset = -8f,
                    BurstAggressionBias = 10f,
                    CapturePointBias = 36f
                }
            },
            Skills = new[]
            {
                new SkillSpec
                {
                    Kind = SkillKind.BastionSiegeToggle,
                    Name = "重装架设压制",
                    EnergyCost = 10f,
                    Cooldown = 9.5f,
                    Range = 31f,
                    Power = 1.28f,
                    Duration = 6.5f
                }
            }
        };

        public static UnitSpec CreateSupport() => new UnitSpec
        {
            SpecId = "valk_support",
            CodeName = "Valk-04",
            DisplayName = "长弓",
            Direction = DesignDirection.Support,
            DefaultPersonality = PersonalityTag.Cautious,
            BaseFirepower = 8.2f,
            FireInterval = 1.35f,
            OptimalRange = 38f,
            MaxRange = 48f,
            MoveSpeed = 6.6f,
            HasMeleeAttack = false,
            PrefersMeleeEngagement = false,
            MobilityEvasion = 0.10f,
            TrackingAccuracy = 0.40f,
            ArmorMitigation = 0.06f,
            ArmorPenetration = 0.85f,
            PrimaryAttackEnergyCost = 0f,
            CanLeapHighGround = true,
            CanCarryAirdrop = false,
            ColorR = 0.34f, ColorG = 0.62f, ColorB = 0.98f,
            Stances = new[]
            {
                CommonFrontline(),
                CommonConserve(),
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialA,
                    Name = "高台反甲",
                    ShortCode = "高台",
                    Description = "优先抢占制高点，超视距穿甲点杀重装目标并提供破甲标定",
                    HighGroundBias = 40f,
                    CautionOffset = 8f
                },
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialB,
                    Name = "贴队护卫",
                    ShortCode = "贴队",
                    Description = "紧跟大部队中后排提供视野标定与集火补充，降低被单切风险",
                    ProtectAllyBias = 28f,
                    CautionOffset = 10f
                }
            },
            Skills = new[]
            {
                new SkillSpec
                {
                    Kind = SkillKind.SupportArmorPierceShot,
                    Name = "穿甲标定狙击",
                    EnergyCost = 13f,
                    Cooldown = 8.5f,
                    Range = 48f,
                    Power = 16.0f,
                    Duration = 5.5f
                }
            }
        };

        public static UnitSpec CreateCommander() => new UnitSpec
        {
            SpecId = "valk_commander",
            CodeName = "Valk-05",
            DisplayName = "调度者",
            Direction = DesignDirection.Commander,
            DefaultPersonality = PersonalityTag.Calm,
            BaseFirepower = 3.2f,
            FireInterval = 1.25f,
            OptimalRange = 26f,
            MaxRange = 34f,
            MoveSpeed = 7.2f,
            HasMeleeAttack = false,
            PrefersMeleeEngagement = false,
            MobilityEvasion = 0.18f,
            TrackingAccuracy = 0.50f,
            ArmorMitigation = 0.10f,
            ArmorPenetration = 0.15f,
            PrimaryAttackEnergyCost = 0f,
            CanLeapHighGround = false,
            CanCarryAirdrop = false,
            ColorR = 0.78f, ColorG = 0.42f, ColorB = 0.98f,
            Stances = new[]
            {
                CommonFrontline(),
                CommonConserve(),
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialA,
                    Name = "地形切割",
                    ShortCode = "切割",
                    Description = "中线游走高频在咽喉槽位部署能量屏障，分割敌阵或掩护撤退",
                    BarrierBias = 36f,
                    CautionOffset = 10f
                },
                new StanceSpec
                {
                    Slot = StanceSlot.SpecialB,
                    Name = "协同增幅",
                    ShortCode = "增幅",
                    Description = "贴近中线主力高频释放战术脉冲，强化己方集火与推进节奏",
                    ProtectAllyBias = 26f,
                    BurstAggressionBias = 10f
                }
            },
            Skills = new[]
            {
                new SkillSpec
                {
                    Kind = SkillKind.CommanderEnergyBarrier,
                    Name = "能量屏障部署",
                    EnergyCost = 6f,
                    Cooldown = 7.5f,
                    Range = 36f,
                    Duration = 10f,
                    MaxActiveDeployables = 1,
                    DeployableHp = 48f
                },
                new SkillSpec
                {
                    Kind = SkillKind.CommanderTacticalPulse,
                    Name = "战术超频脉冲",
                    EnergyCost = 5f,
                    Cooldown = 6.5f,
                    Range = 30f,
                    Duration = 5.0f,
                    Radius = 18f
                }
            }
        };

        public static List<UnitSpec> GetAllPrototypes() => new List<UnitSpec>
        {
            CreateAssault(),
            CreateSkirmisher(),
            CreateBastion(),
            CreateSupport(),
            CreateCommander()
        };

        public static UnitSpec[] DefaultAttackerSquad() => new[]
        {
            CreateAssault(),
            CreateSkirmisher(),
            CreateBastion(),
            CreateSupport(),
            CreateCommander()
        };

        public static UnitSpec[] DefaultDefenderSquad() => new[]
        {
            CreateBastion(),
            CreateAssault(),
            CreateSkirmisher(),
            CreateSupport(),
            CreateCommander()
        };
    }
}
