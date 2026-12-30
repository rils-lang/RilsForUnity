#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace Rils.CSharp
{
    public readonly struct RilsStackFrame
    {
        public RilsStackFrame(string function, string sourceName, ulong spanStart, ulong spanEnd)
        {
            Function = function ?? string.Empty;
            SourceName = sourceName ?? string.Empty;
            SpanStart = spanStart;
            SpanEnd = spanEnd;
        }

        public string Function { get; }
        public string SourceName { get; }
        public ulong SpanStart { get; }
        public ulong SpanEnd { get; }
    }

    public sealed class RilsException : Exception
    {
        internal RilsException(
            RilsStatus status,
            string message,
            string sourceName,
            ulong spanStart,
            ulong spanEnd,
            RilsStackFrame[]? stackTrace = null)
            : base(message)
        {
            Status = status;
            SourceName = sourceName;
            SpanStart = spanStart;
            SpanEnd = spanEnd;
            StackTraceFrames = stackTrace ?? Array.Empty<RilsStackFrame>();
        }

        public RilsStatus Status { get; }

        public string SourceName { get; }

        public ulong SpanStart { get; }

        public ulong SpanEnd { get; }

        public IReadOnlyList<RilsStackFrame> StackTraceFrames { get; }

        public override string ToString()
        {
            string location = string.IsNullOrEmpty(SourceName)
                ? string.Empty
                : $" ({SourceName}:{SpanStart}..{SpanEnd})";
            if (StackTraceFrames.Count == 0)
            {
                return $"{Status}: {Message}{location}";
            }
            var sb = new StringBuilder(128 + StackTraceFrames.Count * 48);
            sb.Append(Status).Append(": ").Append(Message).Append(location);
            sb.AppendLine().Append("Rils stack trace:");
            for (int i = 0; i < StackTraceFrames.Count; i++)
            {
                RilsStackFrame frame = StackTraceFrames[i];
                sb.AppendLine().Append("  at ").Append(frame.Function);
                if (!string.IsNullOrEmpty(frame.SourceName))
                {
                    sb.Append(" (").Append(frame.SourceName).Append(':')
                        .Append(frame.SpanStart).Append("..").Append(frame.SpanEnd).Append(')');
                }
            }
            return sb.ToString();
        }
    }
}
