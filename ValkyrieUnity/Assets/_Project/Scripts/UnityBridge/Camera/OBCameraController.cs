using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using Valkyrie.Simulation.Commands;
using Valkyrie.UnityBridge.Bootstrap;
using Valkyrie.UnityBridge.Map;

namespace Valkyrie.UnityBridge.CameraRig
{
    /// <summary>
    /// Esports OB Director Camera implementing GDD §7.1 Layers 1 & 2:
    /// - Layer 1: 45-60 deg angled RTS/OB view (WASD/Arrows/Middle-drag pan, Wheel zoom, Right-drag orbit)
    /// - Layer 2: Tab toggles Holographic Top-Down Tactical Layer (~84 deg pitch + arena node/edge overlay)
    /// - Works smoothly during Tactical Pause (unscaledDeltaTime) + 3D click on Point A/B/Airdrop for Strategic Focus.
    /// Uses Unity New Input System exclusively (Unity 6 activeInputHandler=1 compatible).
    /// </summary>
    public sealed class OBCameraController : MonoBehaviour
    {
        [Header("Default OB View (Layer 1)")]
        public float DefaultPitch = 52f;
        public float DefaultYaw = 0f;
        public float DefaultDistance = 54f;
        public float MinDistance = 24f;
        public float MaxDistance = 85f;
        public float PanSpeed = 38f;
        public float OrbitSpeed = 0.24f;
        public float ZoomSpeed = 4.5f;

        [Header("Holographic Tactical Layer (Layer 2 - Tab)")]
        public float TacticalPitch = 84f;
        public float TacticalDistance = 78f;

        public bool IsTacticalMode { get; private set; }

        private GreyboxMatchRunner _runner;
        private Camera _camera;

        private Vector3 _focusPoint = new Vector3(0f, 0f, 0f);
        private float _yaw;
        private float _pitch;
        private float _distance;
        private float _savedPitch;
        private float _savedDistance;

        public void Bind(GreyboxMatchRunner runner, Camera cam)
        {
            _runner = runner;
            _camera = cam;
            _yaw = DefaultYaw;
            _pitch = DefaultPitch;
            _distance = DefaultDistance;
            _savedPitch = DefaultPitch;
            _savedDistance = DefaultDistance;
            ApplyCameraTransform(instant: true);
        }

        public void ToggleTacticalLayer()
        {
            IsTacticalMode = !IsTacticalMode;
            if (IsTacticalMode)
            {
                _savedPitch = _pitch;
                _savedDistance = _distance;
                _pitch = TacticalPitch;
                _distance = TacticalDistance;
            }
            else
            {
                _pitch = _savedPitch;
                _distance = _savedDistance;
            }

            if (_runner != null && _runner.Arena != null)
            {
                _runner.Arena.SetTacticalLayerVisible(IsTacticalMode);
            }
        }

        private void Update()
        {
            if (_camera == null) _camera = GetComponent<Camera>() ?? Camera.main;
            float dt = Time.unscaledDeltaTime;

            var kb = Keyboard.current;
            var mouse = Mouse.current;

            bool preMatch = _runner != null && _runner.IsPreMatchOpen;
            bool aimingCard = _runner != null && _runner.IsAimingCard;

            if (kb != null && !preMatch)
            {
                // Tab: Toggle Layer 2 Holographic Tactical View
                if (kb.tabKey.wasPressedThisFrame)
                {
                    ToggleTacticalLayer();
                }

                // Space: Toggle Tactical Pause (camera remains freely movable!)
                if (kb.spaceKey.wasPressedThisFrame && _runner != null)
                {
                    _runner.ToggleTacticalPause();
                }

                // Q: Toggle 0.5x bullet-time slow-mo
                if (kb.qKey.wasPressedThisFrame && _runner != null && !aimingCard)
                {
                    _runner.ToggleSlowMo();
                }

                // WASD / Arrow panning relative to camera yaw
                Vector2 move = Vector2.zero;
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) move.y += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) move.y -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) move.x -= 1f;

                if (move.sqrMagnitude > 0.001f)
                {
                    Quaternion yawRot = Quaternion.Euler(0f, _yaw, 0f);
                    Vector3 fwd = yawRot * Vector3.forward;
                    Vector3 right = yawRot * Vector3.right;
                    _focusPoint += (fwd * move.y + right * move.x).normalized * (PanSpeed * dt);
                }
            }

            if (mouse != null && !preMatch)
            {
                bool pointerOverUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
                Vector2 mousePos = mouse.position.ReadValue();

                if (aimingCard && _runner != null)
                {
                    if (mouse.rightButton.wasPressedThisFrame)
                    {
                        _runner.CancelCardSelection();
                        return;
                    }
                    _runner.UpdateCardAimHover(mousePos, pointerOverUi);
                    if (mouse.leftButton.wasPressedThisFrame && !pointerOverUi)
                    {
                        _runner.TryPlaySelectedCardAtScreenPos(mousePos);
                        return;
                    }
                }

                // Zoom with scroll wheel
                if (!pointerOverUi)
                {
                    float scrollY = mouse.scroll.ReadValue().y;
                    if (Mathf.Abs(scrollY) > 0.01f)
                    {
                        float scrollNorm = Mathf.Clamp(scrollY / 120f, -2f, 2f);
                        _distance = Mathf.Clamp(_distance - scrollNorm * ZoomSpeed, MinDistance, MaxDistance);
                        if (!IsTacticalMode) _savedDistance = _distance;
                    }
                }

                Vector2 delta = mouse.delta.ReadValue();

                // Right mouse drag: free orbit yaw & pitch (works even while paused!)
                if (mouse.rightButton.isPressed && !pointerOverUi && !aimingCard)
                {
                    _yaw += delta.x * OrbitSpeed;
                    if (!IsTacticalMode)
                    {
                        _pitch = Mathf.Clamp(_pitch - delta.y * OrbitSpeed * 0.7f, 35f, 75f);
                        _savedPitch = _pitch;
                    }
                }

                // Middle mouse drag: pan camera
                if (mouse.middleButton.isPressed && !pointerOverUi)
                {
                    Quaternion yawRot = Quaternion.Euler(0f, _yaw, 0f);
                    Vector3 fwd = yawRot * Vector3.forward;
                    Vector3 right = yawRot * Vector3.right;
                    _focusPoint -= (right * delta.x + fwd * delta.y) * 0.08f;
                }

                // Left click on 3D Arena Point A / Point B / Airdrop switches Strategic Focus directly (GDD §7.2)
                if (mouse.leftButton.wasPressedThisFrame && !pointerOverUi && !aimingCard && _runner != null && _camera != null)
                {
                    TryHandleArenaClick(mouse.position.ReadValue());
                }
            }

            _focusPoint.x = Mathf.Clamp(_focusPoint.x, -36f, 36f);
            _focusPoint.z = Mathf.Clamp(_focusPoint.z, -36f, 36f);
            _focusPoint.y = 0f;

            ApplyCameraTransform(instant: false);
        }

        private void TryHandleArenaClick(Vector2 screenPos)
        {
            Ray ray = _camera.ScreenPointToRay(screenPos);
            if (!Physics.Raycast(ray, out RaycastHit hit, 250f)) return;

            var zone = hit.collider.GetComponent<ArenaClickableZone>();
            if (zone == null) return;

            switch (zone.Kind)
            {
                case ArenaClickTargetKind.FocusA:
                    _runner.SetFocus(StrategicFocus.FocusA);
                    break;
                case ArenaClickTargetKind.FocusB:
                    _runner.SetFocus(StrategicFocus.FocusB);
                    break;
                case ArenaClickTargetKind.AirdropZone:
                    if (_runner.World.Airdrop.State.IsWarningOrAvailable)
                    {
                        _runner.SetAirdropPriority(true);
                    }
                    else
                    {
                        _runner.SetFocus(StrategicFocus.SplitPush);
                    }
                    break;
            }
        }

        private void ApplyCameraTransform(bool instant)
        {
            Quaternion rot = Quaternion.Euler(_pitch, _yaw, 0f);
            Vector3 desiredPos = _focusPoint - (rot * Vector3.forward) * _distance;

            if (instant)
            {
                transform.position = desiredPos;
                transform.rotation = rot;
            }
            else
            {
                float lerp = 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime);
                transform.position = Vector3.Lerp(transform.position, desiredPos, lerp);
                transform.rotation = Quaternion.Slerp(transform.rotation, rot, lerp);
            }
        }
    }
}
