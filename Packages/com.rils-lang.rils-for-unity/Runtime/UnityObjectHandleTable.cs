#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Rils.CSharp;
using UnityEngine;

namespace RilsForUnity
{
    /// Owns the Unity-side mapping for opaque Rils object handles.
    /// Handles are runtime-session bound and never transfer Unity object ownership.
    /// Uses a flat open-addressed power-of-2 table for L1-cache-friendly O(1) resolution.
    public sealed class UnityObjectHandleTable : IDisposable
    {
        private struct Slot
        {
            public int ObjectId;
            public uint Generation;
            public uint TypeId;
            public UnityEngine.Object? Target;
        }

        private const int InitialCapacity = 256;
        private Slot[] _slots;
        private int _mask;
        private int _shift;
        private int _count;
        private int _resizeThreshold;
        private readonly Dictionary<int, uint> _generations = new Dictionary<int, uint>();
        private readonly Dictionary<Type, uint> _typeIds = new Dictionary<Type, uint>();
        private bool _disposed;

        public UnityObjectHandleTable()
        {
            SessionId = CreateSessionId();
            _slots = new Slot[InitialCapacity];
            _mask = InitialCapacity - 1;
            _shift = 32 - 8; // log2(256) = 8
            _resizeThreshold = InitialCapacity >> 1;
        }

        public ulong SessionId { get; }
        public int Count => _count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int HashIndex(int objectId) =>
            (int)((unchecked((uint)objectId) * 2654435761U) >> _shift);

        public RilsObjectHandle Acquire(UnityEngine.Object target)
        {
            EnsureOpen();
            if (ReferenceEquals(target, null) || !target) throw new ArgumentNullException(nameof(target));

            int objectId = target.GetInstanceID();
            if (objectId == 0) throw new InvalidOperationException("Unity returned an invalid instance ID.");

            Slot[] slots = _slots;
            int mask = _mask;
            int idx = HashIndex(objectId);
            while (true)
            {
                int key = slots[idx].ObjectId;
                if (key == objectId)
                {
                    UnityEngine.Object? current = slots[idx].Target;
                    if (ReferenceEquals(current, target))
                    {
                        return new RilsObjectHandle(SessionId, objectId, slots[idx].Generation, slots[idx].TypeId);
                    }
                    if (!ReferenceEquals(current, null) && (bool)current)
                    {
                        if (current.GetType() != target.GetType())
                        {
                            throw new InvalidOperationException("A Unity instance ID is already bound to another type.");
                        }
                        return new RilsObjectHandle(SessionId, objectId, slots[idx].Generation, slots[idx].TypeId);
                    }
                    uint replacedGen = NextGeneration(objectId);
                    uint replacedTypeId = GetOrComputeTypeId(target.GetType());
                    slots[idx].Generation = replacedGen;
                    slots[idx].TypeId = replacedTypeId;
                    slots[idx].Target = target;
                    return new RilsObjectHandle(SessionId, objectId, replacedGen, replacedTypeId);
                }
                if (key == 0)
                {
                    break;
                }
                idx = (idx + 1) & mask;
            }

            if (_count >= _resizeThreshold)
            {
                Grow();
                slots = _slots;
                mask = _mask;
                idx = HashIndex(objectId);
                while (slots[idx].ObjectId != 0)
                {
                    idx = (idx + 1) & mask;
                }
            }

            uint generation = NextGeneration(objectId);
            uint typeId = GetOrComputeTypeId(target.GetType());
            slots[idx] = new Slot
            {
                ObjectId = objectId,
                Generation = generation,
                TypeId = typeId,
                Target = target,
            };
            _count++;
            return new RilsObjectHandle(SessionId, objectId, generation, typeId);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryResolve<T>(RilsObjectHandle handle, out T? target) where T : UnityEngine.Object
        {
            if (_disposed || handle.SessionId != SessionId || handle.ObjectId == 0)
            {
                target = null;
                return false;
            }
            int objectId = unchecked((int)handle.ObjectId);
            if (objectId != handle.ObjectId)
            {
                target = null;
                return false;
            }

            Slot[] slots = _slots;
            int mask = _mask;
            int idx = HashIndex(objectId);
            while (true)
            {
                int key = slots[idx].ObjectId;
                if (key == objectId)
                {
                    if (slots[idx].Generation != handle.Generation || slots[idx].TypeId != handle.TypeId)
                    {
                        target = null;
                        return false;
                    }
                    UnityEngine.Object? current = slots[idx].Target;
                    if (ReferenceEquals(current, null) || !(bool)current)
                    {
                        // Immediately release destroyed Unity managed wrapper so GC can reclaim it.
                        RemoveSlotAt(idx);
                        target = null;
                        return false;
                    }
                    if (current is T typed)
                    {
                        target = typed;
                        return true;
                    }
                    target = null;
                    return false;
                }
                if (key == 0)
                {
                    target = null;
                    return false;
                }
                idx = (idx + 1) & mask;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsAlive(RilsObjectHandle handle)
        {
            if (_disposed || handle.SessionId != SessionId || handle.ObjectId == 0)
            {
                return false;
            }
            int objectId = unchecked((int)handle.ObjectId);
            if (objectId != handle.ObjectId)
            {
                return false;
            }

            Slot[] slots = _slots;
            int mask = _mask;
            int idx = HashIndex(objectId);
            while (true)
            {
                int key = slots[idx].ObjectId;
                if (key == objectId)
                {
                    if (slots[idx].Generation != handle.Generation || slots[idx].TypeId != handle.TypeId)
                    {
                        return false;
                    }
                    UnityEngine.Object? current = slots[idx].Target;
                    if (ReferenceEquals(current, null) || !(bool)current)
                    {
                        RemoveSlotAt(idx);
                        return false;
                    }
                    return true;
                }
                if (key == 0)
                {
                    return false;
                }
                idx = (idx + 1) & mask;
            }
        }

        public bool Invalidate(RilsObjectHandle handle)
        {
            if (_disposed || handle.SessionId != SessionId || handle.ObjectId == 0)
            {
                return false;
            }
            int objectId = checked((int)handle.ObjectId);
            Slot[] slots = _slots;
            int mask = _mask;
            int idx = HashIndex(objectId);
            while (true)
            {
                int key = slots[idx].ObjectId;
                if (key == objectId)
                {
                    if (slots[idx].Generation != handle.Generation || slots[idx].TypeId != handle.TypeId)
                    {
                        return false;
                    }
                    RemoveSlotAt(idx);
                    return true;
                }
                if (key == 0)
                {
                    return false;
                }
                idx = (idx + 1) & mask;
            }
        }

        public void PruneDestroyed()
        {
            if (_disposed || _count == 0) return;
            Slot[] slots = _slots;
            for (int idx = 0; idx < slots.Length; idx++)
            {
                if (slots[idx].ObjectId != 0)
                {
                    UnityEngine.Object? target = slots[idx].Target;
                    if (ReferenceEquals(target, null) || !target)
                    {
                        RemoveSlotAt(idx);
                        // Backshift deletion may have pulled an unvisited slot into `idx`.
                        idx--;
                    }
                }
            }
        }

        /// Collects an on-demand breakdown of live and destroyed Unity object slots grouped by CLR type name.
        public void CaptureDiagnostics(
            out int totalSlots,
            out int aliveCount,
            out int destroyedCount,
            Dictionary<string, (int Alive, int Destroyed)> byType)
        {
            totalSlots = 0;
            aliveCount = 0;
            destroyedCount = 0;
            if (_disposed || _count == 0) return;
            Slot[] slots = _slots;
            for (int idx = 0; idx < slots.Length; idx++)
            {
                if (slots[idx].ObjectId == 0) continue;
                totalSlots++;
                UnityEngine.Object? target = slots[idx].Target;
                bool alive = !ReferenceEquals(target, null) && (bool)target;
                if (alive) aliveCount++;
                else destroyedCount++;
                string typeName = ReferenceEquals(target, null)
                    ? "<null>"
                    : target.GetType().Name;
                if (byType.TryGetValue(typeName, out (int Alive, int Destroyed) cur))
                {
                    byType[typeName] = alive ? (cur.Alive + 1, cur.Destroyed) : (cur.Alive, cur.Destroyed + 1);
                }
                else
                {
                    byType[typeName] = alive ? (1, 0) : (0, 1);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            Array.Clear(_slots, 0, _slots.Length);
            _count = 0;
            _generations.Clear();
            _typeIds.Clear();
            _disposed = true;
        }

        private void RemoveSlotAt(int removeIdx)
        {
            Slot[] slots = _slots;
            int mask = _mask;
            int hole = removeIdx;
            int next = (hole + 1) & mask;
            while (slots[next].ObjectId != 0)
            {
                int natural = HashIndex(slots[next].ObjectId);
                // Distance from natural bucket in circular ring.
                if (((hole - natural) & mask) < ((next - natural) & mask))
                {
                    slots[hole] = slots[next];
                    hole = next;
                }
                next = (next + 1) & mask;
            }
            slots[hole] = default;
            _count--;
        }

        private void Grow()
        {
            Slot[] oldSlots = _slots;
            int newCapacity = oldSlots.Length << 1;
            var newSlots = new Slot[newCapacity];
            int newMask = newCapacity - 1;
            int newShift = _shift - 1;

            for (int i = 0; i < oldSlots.Length; i++)
            {
                int key = oldSlots[i].ObjectId;
                if (key == 0) continue;
                int idx = (int)((unchecked((uint)key) * 2654435761U) >> newShift);
                while (newSlots[idx].ObjectId != 0)
                {
                    idx = (idx + 1) & newMask;
                }
                newSlots[idx] = oldSlots[i];
            }

            _slots = newSlots;
            _mask = newMask;
            _shift = newShift;
            _resizeThreshold = newCapacity >> 1;
        }

        private uint NextGeneration(int objectId)
        {
            uint generation = _generations.TryGetValue(objectId, out uint previous)
                ? checked(previous + 1)
                : 1;
            _generations[objectId] = generation;
            return generation;
        }

        private uint GetOrComputeTypeId(Type type)
        {
            if (_typeIds.TryGetValue(type, out uint cached))
            {
                return cached;
            }
            uint computed = StableTypeId(type);
            _typeIds[type] = computed;
            return computed;
        }

        private void EnsureOpen()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(UnityObjectHandleTable));
        }

        private static ulong CreateSessionId()
        {
            ulong value = unchecked((ulong)DateTime.UtcNow.Ticks);
            value ^= unchecked((ulong)Guid.NewGuid().GetHashCode()) << 32;
            return value == 0 ? 1UL : value;
        }

        private static uint StableTypeId(Type type)
        {
            const uint offset = 2166136261;
            const uint prime = 16777619;
            uint hash = offset;
            string name = type.FullName ?? type.Name;
            for (int index = 0; index < name.Length; index++)
            {
                hash ^= name[index];
                hash *= prime;
            }
            return hash == 0 ? 1U : hash;
        }
    }
}
