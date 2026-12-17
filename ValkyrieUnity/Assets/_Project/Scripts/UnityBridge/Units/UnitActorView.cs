using UnityEngine;
using UnityEngine.AI;
using Valkyrie.Simulation.Core;
using Valkyrie.Simulation.Units;
using Valkyrie.UnityBridge.Core;

namespace Valkyrie.UnityBridge.Units
{
    /// <summary>
    /// Stage 1 3D greybox representation of a Valkyrie unit:
    /// Capsule + facing visor + melee lunge & lateral dodge banking + hover bob + team ring + 3D floating energy bar & caution tick.
    /// </summary>
    public sealed class UnitActorView : MonoBehaviour
    {
        public int UnitId { get; private set; }
        public TeamSide Team { get; private set; }

        private Transform _bodyPivot;
        private Renderer _bodyRenderer;
        private Color _baseBodyColor;
        private GameObject _siegeRing;
        private GameObject _inspireRing;
        private Renderer _inspireRingRenderer;
        private GameObject _priorityRing;
        private GameObject _carriedCrate;
        private Collider _pickCollider;
        private NavMeshAgent _navAgent;

        private Transform _energyBarRoot;
        private Transform _energyFillBar;
        private Renderer _energyFillRenderer;
        private Transform _shieldFillBar;
        private Transform _emotionFillBar;
        private Renderer _emotionFillRenderer;
        private Transform _cautionTick;

        public string ActiveBubbleText { get; private set; }
        public float BubbleExpireTime { get; private set; }
        public Vector3 OverheadWorldPos => transform.position + Vector3.up * 2.55f;

        private Vector3 _lastVisualPos;
        private bool _wasAlive = true;
        private float _meleeLungeTimer;
        private float _dodgeFlashTimer;
        private float _inspireFlashTimer;
        private float _hoverPhase;

        public void Initialize(UnitState state)
        {
            UnitId = state.UnitId;
            Team = state.Team;
            _hoverPhase = state.UnitId * 1.1f;
            name = $"Unit_{state.Team}_{state.Spec.CodeName}_{state.Spec.DisplayName}";
            transform.position = state.Position.ToUnity();
            _lastVisualPos = transform.position;

            _bodyPivot = new GameObject("BodyPivot").transform;
            _bodyPivot.SetParent(transform, false);
            _bodyPivot.localPosition = new Vector3(0f, 1.0f, 0f);

            var capsule = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            capsule.name = "CapsuleMesh";
            capsule.transform.SetParent(_bodyPivot, false);
            var col = capsule.GetComponent<CapsuleCollider>();
            if (col != null)
            {
                col.isTrigger = true;
                col.radius = 0.85f; // Generous click target for single-unit tactical cards
                _pickCollider = col;
            }

            Color teamTint = state.Team == TeamSide.Attacker
                ? new Color(0.18f, 0.56f, 0.98f)
                : new Color(0.92f, 0.26f, 0.30f);
            Color roleColor = new Color(state.Spec.ColorR, state.Spec.ColorG, state.Spec.ColorB);
            _baseBodyColor = Color.Lerp(teamTint, roleColor, 0.45f);
            _bodyRenderer = capsule.GetComponent<Renderer>();
            _bodyRenderer.sharedMaterial = GreyboxMaterialUtil.CreateLit(_baseBodyColor, 0.45f);

            // Facing visor bar
            var visor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visor.name = "FacingVisor";
            visor.transform.SetParent(_bodyPivot, false);
            visor.transform.localPosition = new Vector3(0f, 0.45f, 0.42f);
            visor.transform.localScale = new Vector3(0.65f, 0.22f, 0.30f);
            Destroy(visor.GetComponent<Collider>());
            visor.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateLit(new Color(0.95f, 0.98f, 1.0f), 0.7f);

            // Melee energy blade indicator on right side for melee-capable units (D-004 readability)
            if (state.Spec.HasMeleeAttack && state.Spec.PrefersMeleeEngagement)
            {
                var blade = GameObject.CreatePrimitive(PrimitiveType.Cube);
                blade.name = "MeleeBlade";
                blade.transform.SetParent(_bodyPivot, false);
                blade.transform.localPosition = new Vector3(0.55f, 0.05f, 0.50f);
                blade.transform.localScale = new Vector3(0.12f, 0.14f, 1.15f);
                Destroy(blade.GetComponent<Collider>());
                blade.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateLit(new Color(1.0f, 0.88f, 0.28f), 0.8f);
            }

            // Ground team indicator disc
            var ring = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            ring.name = "TeamRing";
            ring.transform.SetParent(transform, false);
            ring.transform.localPosition = new Vector3(0f, 0.05f, 0f);
            ring.transform.localScale = new Vector3(1.5f, 0.04f, 1.5f);
            Destroy(ring.GetComponent<Collider>());
            ring.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(
                new Color(teamTint.r, teamTint.g, teamTint.b, 0.65f));

            // Bastion siege indicator ring
            _siegeRing = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _siegeRing.name = "SiegeIndicator";
            _siegeRing.transform.SetParent(transform, false);
            _siegeRing.transform.localPosition = new Vector3(0f, 0.10f, 0f);
            _siegeRing.transform.localScale = new Vector3(2.3f, 0.05f, 2.3f);
            Destroy(_siegeRing.GetComponent<Collider>());
            _siegeRing.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(1f, 0.72f, 0.15f, 0.55f));
            _siegeRing.SetActive(false);

            // Emotion-full / Inspired golden glow ring (D-006)
            _inspireRing = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _inspireRing.name = "InspireIndicator";
            _inspireRing.transform.SetParent(transform, false);
            _inspireRing.transform.localPosition = new Vector3(0f, 0.08f, 0f);
            _inspireRing.transform.localScale = new Vector3(2.4f, 0.04f, 2.4f);
            Destroy(_inspireRing.GetComponent<Collider>());
            _inspireRingRenderer = _inspireRing.GetComponent<Renderer>();
            _inspireRingRenderer.sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(1.0f, 0.86f, 0.16f, 0.72f));
            _inspireRing.SetActive(false);

            // Priority Focus Target red marker ring (D-006)
            _priorityRing = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            _priorityRing.name = "PriorityTargetRing";
            _priorityRing.transform.SetParent(transform, false);
            _priorityRing.transform.localPosition = new Vector3(0f, 0.12f, 0f);
            _priorityRing.transform.localScale = new Vector3(2.75f, 0.04f, 2.75f);
            Destroy(_priorityRing.GetComponent<Collider>());
            _priorityRing.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(1.0f, 0.16f, 0.16f, 0.65f));
            _priorityRing.SetActive(false);

            // Carried airdrop crate indicator
            _carriedCrate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _carriedCrate.name = "CarriedAirdrop";
            _carriedCrate.transform.SetParent(_bodyPivot, false);
            _carriedCrate.transform.localPosition = new Vector3(0f, 1.25f, -0.35f);
            _carriedCrate.transform.localScale = new Vector3(0.55f, 0.55f, 0.55f);
            Destroy(_carriedCrate.GetComponent<Collider>());
            _carriedCrate.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateLit(new Color(1f, 0.85f, 0.12f));
            _carriedCrate.SetActive(false);

            BuildFloatingEnergyBar(teamTint);

            _navAgent = gameObject.AddComponent<NavMeshAgent>();
            _navAgent.radius = 0.45f;
            _navAgent.height = 1.8f;
            _navAgent.speed = state.Spec.MoveSpeed * 1.45f;
            _navAgent.acceleration = 48f;
            _navAgent.angularSpeed = 720f;
            _navAgent.obstacleAvoidanceType = ObstacleAvoidanceType.LowQualityObstacleAvoidance;
            _navAgent.updateRotation = false;
        }

        private void BuildFloatingEnergyBar(Color teamTint)
        {
            _energyBarRoot = new GameObject("EnergyBar3D").transform;
            _energyBarRoot.SetParent(transform, false);
            _energyBarRoot.localPosition = new Vector3(0f, 2.35f, 0f);

            var bg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            bg.name = "BarBg";
            bg.transform.SetParent(_energyBarRoot, false);
            bg.transform.localScale = new Vector3(1.85f, 0.24f, 1f);
            Destroy(bg.GetComponent<Collider>());
            bg.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.08f, 0.10f, 0.14f, 0.85f));

            var fill = GameObject.CreatePrimitive(PrimitiveType.Quad);
            fill.name = "BarFill";
            fill.transform.SetParent(_energyBarRoot, false);
            fill.transform.localPosition = new Vector3(0f, 0f, -0.01f);
            fill.transform.localScale = new Vector3(1.78f, 0.17f, 1f);
            Destroy(fill.GetComponent<Collider>());
            _energyFillBar = fill.transform;
            _energyFillRenderer = fill.GetComponent<Renderer>();
            _energyFillRenderer.sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(teamTint);

            var tick = GameObject.CreatePrimitive(PrimitiveType.Quad);
            tick.name = "CautionTick";
            tick.transform.SetParent(_energyBarRoot, false);
            tick.transform.localPosition = new Vector3(-0.35f, 0f, -0.02f);
            tick.transform.localScale = new Vector3(0.06f, 0.34f, 1f);
            Destroy(tick.GetComponent<Collider>());
            tick.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(1.0f, 0.90f, 0.12f, 1.0f));
            _cautionTick = tick.transform;

            // Temporary Shield overlay sliver above energy bar
            var shield = GameObject.CreatePrimitive(PrimitiveType.Quad);
            shield.name = "ShieldFill";
            shield.transform.SetParent(_energyBarRoot, false);
            shield.transform.localPosition = new Vector3(0f, 0.11f, -0.02f);
            shield.transform.localScale = new Vector3(0.01f, 0.07f, 1f);
            Destroy(shield.GetComponent<Collider>());
            shield.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.76f, 0.96f, 1.0f, 0.95f));
            _shieldFillBar = shield.transform;
            shield.SetActive(false);

            // Floating 3D Emotion Bar directly underneath Energy Bar (D-006)
            var emoBg = GameObject.CreatePrimitive(PrimitiveType.Quad);
            emoBg.name = "EmotionBg";
            emoBg.transform.SetParent(_energyBarRoot, false);
            emoBg.transform.localPosition = new Vector3(0f, -0.17f, 0f);
            emoBg.transform.localScale = new Vector3(1.85f, 0.10f, 1f);
            Destroy(emoBg.GetComponent<Collider>());
            emoBg.GetComponent<Renderer>().sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(0.08f, 0.08f, 0.10f, 0.85f));

            var emoFill = GameObject.CreatePrimitive(PrimitiveType.Quad);
            emoFill.name = "EmotionFill";
            emoFill.transform.SetParent(_energyBarRoot, false);
            emoFill.transform.localPosition = new Vector3(-0.89f, -0.17f, -0.01f);
            emoFill.transform.localScale = new Vector3(0.01f, 0.07f, 1f);
            Destroy(emoFill.GetComponent<Collider>());
            _emotionFillBar = emoFill.transform;
            _emotionFillRenderer = emoFill.GetComponent<Renderer>();
            _emotionFillRenderer.sharedMaterial = GreyboxMaterialUtil.CreateTransparentUnlit(new Color(1.0f, 0.66f, 0.14f, 0.95f));
        }

        public void ShowReasonBubble(string text, float duration = 2.6f)
        {
            ActiveBubbleText = text;
            BubbleExpireTime = Time.unscaledTime + duration;
        }

        public void TriggerMeleeLunge()
        {
            _meleeLungeTimer = 0.26f;
        }

        public void TriggerDodgeFlash()
        {
            _dodgeFlashTimer = 0.45f;
        }

        public void TriggerInspireFlash()
        {
            _inspireFlashTimer = 0.85f;
        }

        public void Sync(UnitState state, Camera mainCam, float visualDt, bool isPriorityTarget = false)
        {
            if (state.IsAlive != _wasAlive)
            {
                _wasAlive = state.IsAlive;
                _bodyPivot.gameObject.SetActive(state.IsAlive);
                _energyBarRoot.gameObject.SetActive(state.IsAlive);
                if (_pickCollider != null) _pickCollider.enabled = state.IsAlive;
                if (!state.IsAlive)
                {
                    if (_inspireRing != null) _inspireRing.SetActive(false);
                    if (_priorityRing != null) _priorityRing.SetActive(false);
                }
                if (state.IsAlive)
                {
                    Vector3 respawnPos = state.Position.ToUnity();
                    if (_navAgent != null && _navAgent.enabled && _navAgent.isOnNavMesh)
                    {
                        _navAgent.Warp(respawnPos);
                    }
                    transform.position = respawnPos;
                    _lastVisualPos = respawnPos;
                }
            }

            if (!state.IsAlive) return;

            if (_meleeLungeTimer > 0f) _meleeLungeTimer = Mathf.Max(0f, _meleeLungeTimer - visualDt);
            if (_dodgeFlashTimer > 0f) _dodgeFlashTimer = Mathf.Max(0f, _dodgeFlashTimer - visualDt);
            if (_inspireFlashTimer > 0f) _inspireFlashTimer = Mathf.Max(0f, _inspireFlashTimer - Time.unscaledDeltaTime);

            Vector3 logicPos = state.Position.ToUnity();
            bool directAgileMove = state.IsLeaping || state.IsDodging || state.IsClosingForMelee || state.IsRetreating;

            if (directAgileMove)
            {
                // Snappy direct thruster tracking for leaps, dodges, melee dashes, and urgent retreats (D-004)
                if (_navAgent != null && _navAgent.enabled) _navAgent.enabled = false;
                transform.position = Vector3.Lerp(transform.position, logicPos, Mathf.Clamp01(visualDt * 18f));
            }
            else if (_navAgent != null)
            {
                if (!_navAgent.enabled && NavMesh.SamplePosition(logicPos, out var hit, 2.5f, NavMesh.AllAreas))
                {
                    transform.position = hit.position;
                    _navAgent.enabled = true;
                }

                if (_navAgent.enabled && _navAgent.isOnNavMesh)
                {
                    _navAgent.SetDestination(logicPos);
                    if (Vector3.Distance(transform.position, logicPos) > 2.8f)
                    {
                        transform.position = Vector3.Lerp(transform.position, logicPos, Mathf.Clamp01(visualDt * 14f));
                    }
                }
                else
                {
                    transform.position = Vector3.Lerp(transform.position, logicPos, Mathf.Clamp01(visualDt * 14f));
                }
            }

            // Smooth facing orientation
            Vector3 fwd = state.Forward.ToUnity();
            fwd.y = 0f;
            if (fwd.sqrMagnitude > 0.001f)
            {
                Quaternion targetRot = Quaternion.LookRotation(fwd.normalized, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, Mathf.Clamp01(visualDt * 16f));
            }

            // Procedural hover-bob + kinetic banking tilt + melee lunge kick (GDD §8.3 & D-004)
            Vector3 vel = visualDt > 0.0001f ? (transform.position - _lastVisualPos) / visualDt : Vector3.zero;
            _lastVisualPos = transform.position;
            Vector3 localVel = transform.InverseTransformDirection(vel);

            _hoverPhase += visualDt * (state.IsSieged ? 1.0f : 4.2f);
            float hoverY = state.IsSieged ? 0f : Mathf.Sin(_hoverPhase) * 0.09f;
            float lungeZ = _meleeLungeTimer > 0f ? Mathf.Sin((_meleeLungeTimer / 0.26f) * Mathf.PI) * 0.75f : 0f;
            _bodyPivot.localPosition = new Vector3(0f, 1.0f + hoverY, lungeZ);

            float pitchTilt = Mathf.Clamp(localVel.z * 2.8f + (_meleeLungeTimer > 0f ? 22f : 0f), -22f, 32f);
            float rollTilt = Mathf.Clamp(-localVel.x * 3.2f, -26f, 26f);
            _bodyPivot.localRotation = Quaternion.Slerp(_bodyPivot.localRotation, Quaternion.Euler(pitchTilt, 0f, rollTilt), Mathf.Clamp01(visualDt * 14f));

            // Bright cyan flash during active Jet-Dodge / gold tint when Inspired
            Color bodyCol = _baseBodyColor;
            if (state.IsInspired)
            {
                float glow = 0.25f + 0.15f * Mathf.Sin(Time.unscaledTime * 8f);
                bodyCol = Color.Lerp(bodyCol, new Color(1.0f, 0.88f, 0.24f), glow);
            }
            if (_inspireFlashTimer > 0f)
            {
                bodyCol = Color.Lerp(bodyCol, new Color(1.0f, 0.96f, 0.55f), _inspireFlashTimer / 0.85f);
            }
            if (_dodgeFlashTimer > 0f)
            {
                bodyCol = Color.Lerp(bodyCol, new Color(0.82f, 0.98f, 1.0f), _dodgeFlashTimer / 0.45f);
            }
            if (_bodyRenderer.material.HasProperty("_BaseColor")) _bodyRenderer.material.SetColor("_BaseColor", bodyCol);
            if (_bodyRenderer.material.HasProperty("_Color")) _bodyRenderer.material.SetColor("_Color", bodyCol);

            _siegeRing.SetActive(state.IsSieged);
            _carriedCrate.SetActive(state.CarriedAirdrop != AirdropItemType.None);

            // Emotion ready / Inspired ring
            bool showInspire = state.IsInspired || state.IsEmotionFull;
            if (_inspireRing.activeSelf != showInspire) _inspireRing.SetActive(showInspire);
            if (showInspire)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * (state.IsInspired ? 10f : 6f));
                float scale = state.IsInspired ? (2.65f + pulse * 0.45f) : (2.05f + pulse * 0.28f);
                _inspireRing.transform.localScale = new Vector3(scale, 0.04f, scale);
                Color ringCol = state.IsInspired
                    ? new Color(1.0f, 0.94f, 0.30f, 0.68f + pulse * 0.24f)
                    : new Color(1.0f, 0.72f, 0.14f, 0.35f + pulse * 0.30f);
                if (_inspireRingRenderer.material.HasProperty("_BaseColor")) _inspireRingRenderer.material.SetColor("_BaseColor", ringCol);
                if (_inspireRingRenderer.material.HasProperty("_Color")) _inspireRingRenderer.material.SetColor("_Color", ringCol);
            }

            if (_priorityRing.activeSelf != isPriorityTarget) _priorityRing.SetActive(isPriorityTarget);
            if (isPriorityTarget)
            {
                float pScale = 2.65f + 0.25f * Mathf.Sin(Time.unscaledTime * 7f);
                _priorityRing.transform.localScale = new Vector3(pScale, 0.04f, pScale);
            }

            // Floating 3D Energy Bar & Dynamic Caution Tick
            float pct = Mathf.Clamp01(state.EnergyPercent / 100f);
            float fullW = 1.78f;
            _energyFillBar.localScale = new Vector3(Mathf.Max(0.01f, fullW * pct), 0.17f, 1f);
            _energyFillBar.localPosition = new Vector3(-fullW * 0.5f * (1f - pct), 0f, -0.01f);

            Color barCol = state.Team == TeamSide.Attacker
                ? new Color(0.22f, 0.78f, 1.0f, 1f)
                : new Color(1.0f, 0.32f, 0.34f, 1f);
            if (state.IsBelowCaution)
            {
                float blink = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 9f);
                barCol = Color.Lerp(barCol, new Color(1.0f, 0.85f, 0.15f, 1f), blink);
            }
            if (_energyFillRenderer.material.HasProperty("_BaseColor")) _energyFillRenderer.material.SetColor("_BaseColor", barCol);
            if (_energyFillRenderer.material.HasProperty("_Color")) _energyFillRenderer.material.SetColor("_Color", barCol);

            float cautionPct = Mathf.Clamp01(state.EffectiveCautionThreshold / 100f);
            _cautionTick.localPosition = new Vector3(-fullW * 0.5f + fullW * cautionPct, 0f, -0.02f);

            // Shield bar sliver
            bool hasShield = state.Shield > 0.5f;
            if (_shieldFillBar.gameObject.activeSelf != hasShield) _shieldFillBar.gameObject.SetActive(hasShield);
            if (hasShield)
            {
                float sPct = Mathf.Clamp01(state.Shield / 40f);
                _shieldFillBar.localScale = new Vector3(Mathf.Max(0.02f, fullW * sPct), 0.07f, 1f);
                _shieldFillBar.localPosition = new Vector3(-fullW * 0.5f * (1f - sPct), 0.11f, -0.02f);
            }

            // Emotion bar fill
            float emoPct = state.IsInspired ? 1f : Mathf.Clamp01(state.Emotion / 100f);
            _emotionFillBar.localScale = new Vector3(Mathf.Max(0.01f, fullW * emoPct), 0.07f, 1f);
            _emotionFillBar.localPosition = new Vector3(-fullW * 0.5f * (1f - emoPct), -0.17f, -0.01f);
            Color emoCol = state.IsInspired
                ? new Color(1.0f, 0.98f, 0.45f, 1f)
                : state.IsEmotionFull
                    ? Color.Lerp(new Color(1.0f, 0.72f, 0.12f, 1f), new Color(1.0f, 1.0f, 0.72f, 1f), 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 10f))
                    : new Color(1.0f, 0.56f, 0.16f, 0.95f);
            if (_emotionFillRenderer.material.HasProperty("_BaseColor")) _emotionFillRenderer.material.SetColor("_BaseColor", emoCol);
            if (_emotionFillRenderer.material.HasProperty("_Color")) _emotionFillRenderer.material.SetColor("_Color", emoCol);

            if (mainCam != null)
            {
                _energyBarRoot.rotation = mainCam.transform.rotation;
            }
        }
    }
}
