#nullable enable
using Rils.Unity;
using UnityEngine;
using UnityEngine.UI;

namespace RilsForUnity.Demo
{
    /// Minimal C# bridge forwarding UGUI Button clicks to the Rils Event Bus.
    [RequireComponent(typeof(Button))]
    public sealed class RilsUiButtonBridge : MonoBehaviour
    {
        [SerializeField] private string _eventName = string.Empty;

        private Button? _button;

        public string EventName
        {
            get => _eventName;
            set => _eventName = value ?? string.Empty;
        }

        private void Awake()
        {
            _button = GetComponent<Button>();
            if (_button != null)
            {
                _button.onClick.AddListener(OnClicked);
            }
        }

        private void OnDestroy()
        {
            if (_button != null)
            {
                _button.onClick.RemoveListener(OnClicked);
            }
        }

        private void OnClicked()
        {
            if (!string.IsNullOrEmpty(_eventName))
            {
                RilsEventBus.BroadcastRaw("mini_game::UiButtonEvent", b => b.Set("action", _eventName));
            }
        }
    }
}
