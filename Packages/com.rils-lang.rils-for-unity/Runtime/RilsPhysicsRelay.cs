#nullable enable
using UnityEngine;

namespace Rils.Unity
{
    /// Dynamically attached hidden relay forwarding Unity trigger and collision callbacks
    /// to a sibling `RilsBehaviour` that implements at least one non-empty `RilsPhysicsBehaviour` hook.
    [AddComponentMenu("")]
    internal sealed class RilsPhysicsRelay : MonoBehaviour
    {
        private RilsBehaviour? _owner;

        internal void Bind(RilsBehaviour owner)
        {
            _owner = owner;
            hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
        }

        internal void Unbind()
        {
            _owner = null;
        }

        private void OnTriggerEnter(Collider other)
        {
            if (_owner != null && other != null)
            {
                _owner.DispatchPhysicsCallback(RilsPhysicsEventKind.TriggerEnter, other.gameObject);
            }
        }

        private void OnTriggerExit(Collider other)
        {
            if (_owner != null && other != null)
            {
                _owner.DispatchPhysicsCallback(RilsPhysicsEventKind.TriggerExit, other.gameObject);
            }
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (_owner != null && collision != null && collision.gameObject != null)
            {
                _owner.DispatchPhysicsCallback(RilsPhysicsEventKind.CollisionEnter, collision.gameObject);
            }
        }

        private void OnCollisionExit(Collision collision)
        {
            if (_owner != null && collision != null && collision.gameObject != null)
            {
                _owner.DispatchPhysicsCallback(RilsPhysicsEventKind.CollisionExit, collision.gameObject);
            }
        }
    }

    internal enum RilsPhysicsEventKind
    {
        TriggerEnter,
        TriggerExit,
        CollisionEnter,
        CollisionExit,
    }
}
