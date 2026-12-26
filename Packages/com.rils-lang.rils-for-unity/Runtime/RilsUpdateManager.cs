#nullable enable
using UnityEngine;

namespace Rils.Unity
{
    /// Single centralized Unity `MonoBehaviour` driver that ticks all active `RilsBehaviour`
    /// instances in contiguous per-crate native batches (`Update`, `FixedUpdate`, `LateUpdate`),
    /// avoiding per-behaviour Unity message dispatch overhead.
    [AddComponentMenu("")]
    internal sealed class RilsUpdateManager : MonoBehaviour
    {
        private RilsUnityRuntime? _runtime;

        internal static RilsUpdateManager Create(RilsUnityRuntime runtime)
        {
            var go = new GameObject("[RilsUpdateManager]")
            {
                hideFlags = HideFlags.HideAndDontSave,
            };
            if (Application.isPlaying)
            {
                DontDestroyOnLoad(go);
            }
            var manager = go.AddComponent<RilsUpdateManager>();
            manager._runtime = runtime;
            return manager;
        }

        private void Update()
        {
            _runtime?.TickUpdates(Time.deltaTime);
        }

        private void FixedUpdate()
        {
            _runtime?.TickFixedUpdates(Time.fixedDeltaTime);
        }

        private void LateUpdate()
        {
            _runtime?.TickLateUpdates(Time.deltaTime);
        }

        internal void DestroyRunner()
        {
            _runtime = null;
            if (gameObject != null)
            {
                if (Application.isPlaying) Destroy(gameObject);
                else DestroyImmediate(gameObject);
            }
        }
    }
}
