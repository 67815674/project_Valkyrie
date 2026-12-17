using System.Collections.Generic;

namespace Valkyrie.Simulation.Core
{
    public enum TeamSide
    {
        Neutral = 0,
        Attacker = 1,
        Defender = 2
    }

    public enum SimEventType
    {
        ShotFired = 0,
        SkillTriggered = 1,
        UnitMovedSlot = 2,
        UnitEjected = 3,
        UnitRespawned = 4,
        BarrierSpawned = 5,
        BarrierDestroyed = 6,
        AirdropWarned = 7,
        AirdropSpawned = 8,
        AirdropPicked = 9,
        AirdropDelivered = 10,
        TempoAutoReverted = 11,
        SynergyWindowTriggered = 12,
        PointOwnerChanged = 13,
        MatchEnded = 14,
        ReasonBubble = 15,
        MeleeSlash = 16,
        UnitDodged = 17,
        EmotionReady = 18,
        UnitInspired = 19,
        CardDealt = 20,
        CardPlayed = 21,
        TeamBuffApplied = 22,
        PlaybookPhaseChanged = 23,
        SmokeDeployed = 24,
        CrossfireTriggered = 25
    }

    public struct SimEvent
    {
        public float Timestamp;
        public SimEventType Type;
        public TeamSide Team;
        public int SourceUnitId;
        public int TargetUnitId;
        public int NodeOrSlotId;
        public float Value;
        public SimVec3 FromPos;
        public SimVec3 ToPos;
        public string Message;
    }

    public sealed class SimEventBus
    {
        private readonly List<SimEvent> _pending = new List<SimEvent>(128);
        private readonly List<SimEvent> _history = new List<SimEvent>(512);
        private const int MaxHistory = 1024;

        public IReadOnlyList<SimEvent> History => _history;

        public void Emit(SimEvent evt)
        {
            _pending.Add(evt);
            if (_history.Count >= MaxHistory)
            {
                _history.RemoveAt(0);
            }
            _history.Add(evt);
        }

        public void DrainTo(List<SimEvent> destination)
        {
            destination.Clear();
            if (_pending.Count == 0) return;
            destination.AddRange(_pending);
            _pending.Clear();
        }

        public void ClearPending()
        {
            _pending.Clear();
        }
    }
}
