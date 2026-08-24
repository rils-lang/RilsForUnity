#nullable enable
using System.Text;
using UnityEngine;

namespace Rils.Unity
{
    internal sealed class RilsUnityOutput
    {
        private readonly Object _context;
        private readonly StringBuilder _pending = new StringBuilder();

        internal RilsUnityOutput(Object context)
        {
            _context = context;
        }

        internal void Write(string text, bool newline)
        {
            int start = 0;
            for (int index = 0; index < text.Length; index++)
            {
                if (text[index] != '\n') continue;
                Append(text, start, index - start);
                EmitLine();
                start = index + 1;
            }
            Append(text, start, text.Length - start);
            if (newline) EmitLine();
        }

        internal void Flush()
        {
            if (_pending.Length > 0) EmitLine();
        }

        private void EmitLine()
        {
            string line = _pending.ToString();
            _pending.Clear();
            Debug.Log(line, _context);
        }

        private void Append(string text, int start, int length)
        {
            if (length > 0 && text[start + length - 1] == '\r') length--;
            if (length > 0) _pending.Append(text, start, length);
        }
    }
}
