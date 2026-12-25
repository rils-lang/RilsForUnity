#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace Rils.Unity
{
    internal sealed class RilsUnityOutput
    {
        private readonly Stack<UnityEngine.Object?> _contexts = new Stack<UnityEngine.Object?>();
        private readonly StringBuilder _pending = new StringBuilder();
        private readonly StringBuilder _pendingError = new StringBuilder();

        internal RilsUnityOutput(UnityEngine.Object? defaultContext = null)
        {
            if (defaultContext != null)
            {
                _contexts.Push(defaultContext);
            }
        }

        internal ContextScope PushContext(UnityEngine.Object? context)
        {
            _contexts.Push(context);
            return new ContextScope(this);
        }

        internal void Write(string text, bool newline) =>
            WriteTo(_pending, isError: false, text, newline);

        internal void WriteError(string text, bool newline) =>
            WriteTo(_pendingError, isError: true, text, newline);

        internal void Flush()
        {
            if (_pending.Length > 0) EmitLine(_pending, isError: false);
            if (_pendingError.Length > 0) EmitLine(_pendingError, isError: true);
        }

        private void PopContext()
        {
            Flush();
            if (_contexts.Count > 0)
            {
                _contexts.Pop();
            }
        }

        private void WriteTo(StringBuilder buffer, bool isError, string text, bool newline)
        {
            int start = 0;
            for (int index = 0; index < text.Length; index++)
            {
                if (text[index] != '\n') continue;
                Append(buffer, text, start, index - start);
                EmitLine(buffer, isError);
                start = index + 1;
            }
            Append(buffer, text, start, text.Length - start);
            if (newline) EmitLine(buffer, isError);
        }

        private void EmitLine(StringBuilder buffer, bool isError)
        {
            string line = buffer.ToString();
            buffer.Clear();
            UnityEngine.Object? context = _contexts.Count > 0 ? _contexts.Peek() : null;
            if (isError) Debug.LogError(line, context);
            else Debug.Log(line, context);
        }

        private static void Append(StringBuilder buffer, string text, int start, int length)
        {
            if (length > 0 && text[start + length - 1] == '\r') length--;
            if (length > 0) buffer.Append(text, start, length);
        }

        internal readonly struct ContextScope : IDisposable
        {
            private readonly RilsUnityOutput _owner;

            internal ContextScope(RilsUnityOutput owner)
            {
                _owner = owner;
            }

            public void Dispose() => _owner.PopContext();
        }
    }
}
