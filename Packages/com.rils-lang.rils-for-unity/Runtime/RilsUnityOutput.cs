#nullable enable
using System.Text;
using UnityEngine;

namespace Rils.Unity
{
    internal sealed class RilsUnityOutput
    {
        private readonly Object _context;
        private readonly StringBuilder _pending = new StringBuilder();
        private readonly StringBuilder _pendingError = new StringBuilder();

        internal RilsUnityOutput(Object context)
        {
            _context = context;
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
            if (isError) Debug.LogError(line, _context);
            else Debug.Log(line, _context);
        }

        private static void Append(StringBuilder buffer, string text, int start, int length)
        {
            if (length > 0 && text[start + length - 1] == '\r') length--;
            if (length > 0) buffer.Append(text, start, length);
        }
    }
}
