#nullable enable
#if MATRIX_UGUI
using UnityEngine;
using UnityEngine.EventSystems;

namespace Feeder.MCP.Editor.Playtest
{
    // One finger a flow moves for 'drag'. The StandaloneInputModule reads it through inputOverride like a real touch, so
    // the drag meets the rules a player's finger meets (drag threshold, no drag while the cursor is locked). Another input
    // module does not read touches through BaseInput: the finger then sends the pointer and drag events itself.
    public sealed class PlaytestFinger : BaseInput
    {
        // a finger a stopped flow never lifted lets go on its own
        const float AbandonSeconds = 2f;

        Vector2 _position;
        Vector2 _delta;
        TouchPhase _phase = TouchPhase.Began;
        float _touched;
        BaseInputModule? _module;
        BaseInput? _previous;
        PointerEventData? _direct;
        bool _dragging;

        /// <summary>False when the input module ignores BaseInput and the events go straight to the UI.</summary>
        public bool ThroughInputModule => _module != null;

        public static PlaytestFinger Press(Vector2 screen)
        {
            var go = new GameObject("Matrix Playtest Finger") { hideFlags = HideFlags.HideAndDontSave };
            var finger = go.AddComponent<PlaytestFinger>();
            finger._position = screen;
            finger._touched = Time.unscaledTime;
            var module = EventSystem.current != null ? EventSystem.current.currentInputModule : null;
            if (module is StandaloneInputModule)
            {
                finger._module = module;
                finger._previous = module.inputOverride;
                module.inputOverride = finger;
            }
            else
                finger.DirectDown();
            return finger;
        }

        public void MoveTo(Vector2 screen)
        {
            _delta = screen - _position;
            _position = screen;
            _phase = _delta.sqrMagnitude > 0f ? TouchPhase.Moved : TouchPhase.Stationary;
            _touched = Time.unscaledTime;
            if (_module == null)
                DirectMove();
        }

        public void Lift()
        {
            _delta = Vector2.zero;
            _phase = TouchPhase.Ended;
            _touched = Time.unscaledTime;
            if (_module == null)
                DirectUp();
        }

        /// <summary>Call a frame after <see cref="Lift"/>, once the input module has read the lifted touch.</summary>
        public void Release()
        {
            if (_module != null && _module.inputOverride == this)
                _module.inputOverride = _previous;
            _module = null;
            Destroy(gameObject);
        }

        void Update()
        {
            if (Time.unscaledTime - _touched > AbandonSeconds)
            {
                if (_phase != TouchPhase.Ended)
                    Lift();
                Release();
            }
        }

        public override bool touchSupported => true;
        public override int touchCount => 1;

        public override Touch GetTouch(int index) => new Touch
        {
            fingerId = 0,
            position = _position,
            rawPosition = _position,
            deltaPosition = _delta,
            phase = _phase,
            tapCount = 1,
            pressure = 1f,
            maximumPossiblePressure = 1f,
            type = TouchType.Direct,
        };

        void DirectDown()
        {
            var eventSystem = EventSystem.current;
            if (eventSystem == null)
                return;
            var hits = new System.Collections.Generic.List<RaycastResult>();
            eventSystem.RaycastAll(new PointerEventData(eventSystem) { position = _position }, hits);
            var raycast = hits.Count > 0 ? hits[0] : new RaycastResult { screenPosition = _position };
            _direct = new PointerEventData(eventSystem)
            {
                position = _position,
                pressPosition = _position,
                button = PointerEventData.InputButton.Left,
                pointerCurrentRaycast = raycast,
                pointerPressRaycast = raycast,
                useDragThreshold = true,
            };
            if (raycast.gameObject == null)
                return;
            _direct.pointerPress = ExecuteEvents.ExecuteHierarchy(raycast.gameObject, _direct, ExecuteEvents.pointerDownHandler);
            _direct.rawPointerPress = raycast.gameObject;
            _direct.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(raycast.gameObject);
            if (_direct.pointerDrag != null)
                ExecuteEvents.Execute(_direct.pointerDrag, _direct, ExecuteEvents.initializePotentialDrag);
        }

        void DirectMove()
        {
            if (_direct?.pointerDrag == null)
                return;
            _direct.delta = _delta;
            _direct.position = _position;
            if (!_dragging && (_position - _direct.pressPosition).sqrMagnitude >= Sq(EventSystem.current != null ? EventSystem.current.pixelDragThreshold : 10))
            {
                ExecuteEvents.Execute(_direct.pointerDrag, _direct, ExecuteEvents.beginDragHandler);
                _direct.dragging = _dragging = true;
            }
            if (_dragging)
                ExecuteEvents.Execute(_direct.pointerDrag, _direct, ExecuteEvents.dragHandler);
        }

        void DirectUp()
        {
            if (_direct == null)
                return;
            _direct.position = _position;
            if (_direct.pointerPress != null)
                ExecuteEvents.Execute(_direct.pointerPress, _direct, ExecuteEvents.pointerUpHandler);
            if (_dragging && _direct.pointerDrag != null)
                ExecuteEvents.Execute(_direct.pointerDrag, _direct, ExecuteEvents.endDragHandler);
            _direct = null;
            _dragging = false;
        }

        static float Sq(float value) => value * value;
    }
}
#endif
