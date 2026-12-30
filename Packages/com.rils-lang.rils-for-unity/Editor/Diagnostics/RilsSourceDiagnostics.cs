#nullable enable
using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Rils.CSharp;
using UnityEditor;
using UnityEngine;

namespace Rils.Unity.Editor
{
    internal readonly struct RilsSourceLocation
    {
        internal readonly string AssetPath;
        internal readonly string FullPath;
        internal readonly int Line;
        internal readonly int Column;
        internal readonly int EndLine;
        internal readonly int EndColumn;
        internal readonly string Snippet;

        internal RilsSourceLocation(
            string assetPath,
            string fullPath,
            int line,
            int column,
            int endLine,
            int endColumn,
            string snippet)
        {
            AssetPath = assetPath;
            FullPath = fullPath;
            Line = line;
            Column = column;
            EndLine = endLine;
            EndColumn = endColumn;
            Snippet = snippet;
        }

        internal bool HasFile => !string.IsNullOrEmpty(FullPath) && Line > 0;

        internal string DisplayPath => !string.IsNullOrEmpty(AssetPath) ? AssetPath : FullPath;
    }

    /// Converts byte-offset spans from `RilsException` into exact 1-based line/column positions,
    /// caret-highlighted source snippets, and clickable Unity Console hyperlinks (`<a href="..." line="...">`).
    [InitializeOnLoad]
    internal static class RilsSourceDiagnostics
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        static RilsSourceDiagnostics()
        {
            RilsBehaviour.EditorFormatRuntimeError = FormatRuntimeErrorForBehaviour;
            RilsBehaviour.EditorResolveStackFrames = ResolveStackFrames;
        }

        internal static RilsException? UnwrapRilsException(Exception? exception)
        {
            for (Exception? current = exception; current != null; current = current.InnerException)
            {
                if (current is RilsException rilsEx)
                {
                    return rilsEx;
                }
            }
            return null;
        }

        internal static bool TryResolveLocation(
            string? sourceName,
            ulong spanStart,
            ulong spanEnd,
            out RilsSourceLocation location)
        {
            location = default;
            if (string.IsNullOrWhiteSpace(sourceName))
            {
                return false;
            }

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string fullPath = ResolveFullPath(projectRoot, sourceName!);
            string assetPath = ToAssetRelativePath(projectRoot, fullPath);

            if (!File.Exists(fullPath))
            {
                location = new RilsSourceLocation(assetPath, fullPath, 1, 1, 1, 1, string.Empty);
                return false;
            }

            byte[] bytes;
            try
            {
                bytes = File.ReadAllBytes(fullPath);
            }
            catch
            {
                return false;
            }

            int startByte = (int)Math.Min(spanStart, (ulong)bytes.Length);
            int endByte = (int)Math.Min(Math.Max(spanEnd, spanStart), (ulong)bytes.Length);

            ComputeLineColFromUtf8ByteOffset(bytes, startByte, out int line, out int col);
            ComputeLineColFromUtf8ByteOffset(bytes, endByte, out int endLine, out int endCol);
            string snippet = BuildSnippet(bytes, line, col, endLine, endCol);

            location = new RilsSourceLocation(assetPath, fullPath, line, col, endLine, endCol, snippet);
            return true;
        }

        internal static string FormatCompileError(
            string entryAssetPath,
            Exception exception,
            out RilsSourceLocation? resolvedLocation)
        {
            resolvedLocation = null;
            RilsException? rilsEx = UnwrapRilsException(exception);
            if (rilsEx == null)
            {
                return $"[RilsBuild] Failed to compile '{entryAssetPath}': {exception.Message}";
            }

            string sourceCandidate = !string.IsNullOrWhiteSpace(rilsEx.SourceName)
                ? rilsEx.SourceName
                : entryAssetPath;

            if (TryResolveLocation(sourceCandidate, rilsEx.SpanStart, rilsEx.SpanEnd, out RilsSourceLocation loc))
            {
                resolvedLocation = loc;
                string link = FormatConsoleLink(loc);
                var sb = new StringBuilder(256);
                sb.Append("[RilsBuild] ").Append(rilsEx.Status).Append(": ").Append(rilsEx.Message)
                    .AppendLine()
                    .Append("  --> ").Append(link);
                if (!string.IsNullOrEmpty(loc.Snippet))
                {
                    sb.AppendLine().Append(loc.Snippet);
                }
                return sb.ToString();
            }

            return $"[RilsBuild] Failed to compile '{entryAssetPath}': {rilsEx.Status}: {rilsEx.Message}";
        }

        private static string? FormatRuntimeErrorForBehaviour(
            string behaviourName,
            string lifecycleHook,
            Exception exception,
            out string? errorSourcePath,
            out int errorLine)
        {
            errorSourcePath = null;
            errorLine = 0;

            RilsException? rilsEx = UnwrapRilsException(exception);
            if (rilsEx == null)
            {
                return null;
            }

            var sb = new StringBuilder(384);
            sb.Append("[RilsRuntime] '").Append(behaviourName).Append("'.").Append(lifecycleHook)
                .Append(" failed (").Append(rilsEx.Status).Append("): ").Append(rilsEx.Message);

            if (TryResolveLocation(rilsEx.SourceName, rilsEx.SpanStart, rilsEx.SpanEnd, out RilsSourceLocation loc))
            {
                errorSourcePath = loc.DisplayPath;
                errorLine = loc.Line;
                sb.AppendLine().Append("  --> ").Append(FormatConsoleLink(loc));
                if (!string.IsNullOrEmpty(loc.Snippet))
                {
                    sb.AppendLine().Append(loc.Snippet);
                }
            }

            if (rilsEx.StackTraceFrames.Count > 0)
            {
                sb.AppendLine().Append("Rils stack trace:");
                for (int i = 0; i < rilsEx.StackTraceFrames.Count; i++)
                {
                    RilsStackFrame frame = rilsEx.StackTraceFrames[i];
                    string fnName = string.IsNullOrEmpty(frame.Function) ? "<anonymous>" : frame.Function;
                    sb.AppendLine().Append("  at ").Append(fnName);
                    if (TryResolveLocation(frame.SourceName, frame.SpanStart, frame.SpanEnd, out RilsSourceLocation frameLoc))
                    {
                        if (string.IsNullOrEmpty(errorSourcePath))
                        {
                            errorSourcePath = frameLoc.DisplayPath;
                            errorLine = frameLoc.Line;
                        }
                        sb.Append(" (").Append(FormatConsoleLink(frameLoc)).Append(')');
                    }
                    else if (!string.IsNullOrEmpty(frame.SourceName))
                    {
                        sb.Append(" (").Append(frame.SourceName).Append(')');
                    }
                }
            }

            return sb.ToString();
        }

        internal static RilsResolvedStackFrame[] ResolveStackFrames(Exception? exception)
        {
            RilsException? rilsEx = UnwrapRilsException(exception);
            if (rilsEx == null || rilsEx.StackTraceFrames.Count == 0)
            {
                return Array.Empty<RilsResolvedStackFrame>();
            }
            var resolved = new RilsResolvedStackFrame[rilsEx.StackTraceFrames.Count];
            for (int i = 0; i < rilsEx.StackTraceFrames.Count; i++)
            {
                RilsStackFrame f = rilsEx.StackTraceFrames[i];
                if (TryResolveLocation(f.SourceName, f.SpanStart, f.SpanEnd, out RilsSourceLocation loc))
                {
                    resolved[i] = new RilsResolvedStackFrame(f.Function, loc.DisplayPath, loc.Line, loc.Column);
                }
                else
                {
                    resolved[i] = new RilsResolvedStackFrame(f.Function, f.SourceName, 0, 0);
                }
            }
            return resolved;
        }

        internal static string FormatConsoleLink(RilsSourceLocation loc)
        {
            string href = (!string.IsNullOrEmpty(loc.AssetPath) ? loc.AssetPath : loc.FullPath)
                .Replace('\\', '/');
            return $"<a href=\"{href}\" line=\"{loc.Line}\">{href}:{loc.Line}:{loc.Column}</a>";
        }

        /// Searches a `.rils` script or owning crate source tree for the declaration of `entryId`
        /// (`struct <ShortName>` or `impl RilsBehaviour for <ShortName>`) so Inspector/Dashboard
        /// "Open Source" buttons jump straight to the exact line.
        internal static bool TryFindEntryDefinition(
            RilsEntryAsset? entry,
            out string resolvedPath,
            out int lineNumber)
        {
            resolvedPath = string.Empty;
            lineNumber = 1;
            if (entry == null) return false;

            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string sourcePath = entry.SourceName;
            string shortName = entry.EntryId;
            int sep = shortName.LastIndexOf("::", StringComparison.Ordinal);
            if (sep >= 0 && sep + 2 < shortName.Length)
            {
                shortName = shortName.Substring(sep + 2);
            }

            var candidateFiles = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(sourcePath))
            {
                string entryFull = ResolveFullPath(projectRoot, sourcePath);
                if (File.Exists(entryFull))
                {
                    candidateFiles.Add(entryFull);
                }
            }

            if (entry.IsProjectBacked && entry.Project != null && entry.Project.SourceDirectories != null)
            {
                string manifestFull = ResolveFullPath(projectRoot, entry.Project.ManifestAssetPath);
                string crateRoot = Path.GetDirectoryName(manifestFull) ?? projectRoot;
                foreach (string srcDir in entry.Project.SourceDirectories)
                {
                    if (string.IsNullOrWhiteSpace(srcDir)) continue;
                    string dirFull = Path.GetFullPath(Path.Combine(crateRoot, srcDir));
                    if (!Directory.Exists(dirFull)) continue;
                    foreach (string file in Directory.GetFiles(dirFull, "*.rils", SearchOption.AllDirectories))
                    {
                        if (!candidateFiles.Contains(file))
                        {
                            candidateFiles.Add(file);
                        }
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(shortName))
            {
                var structRegex = new Regex($@"\bstruct\s+{Regex.Escape(shortName)}\b", RegexOptions.Compiled);
                var implRegex = new Regex($@"\bimpl\s+RilsBehaviour\s+for\s+(?:[A-Za-z0-9_]+::)*{Regex.Escape(shortName)}\b", RegexOptions.Compiled);

                foreach (string file in candidateFiles)
                {
                    if (TryFindLineMatching(file, structRegex, out int foundLine))
                    {
                        resolvedPath = file;
                        lineNumber = foundLine;
                        return true;
                    }
                }
                foreach (string file in candidateFiles)
                {
                    if (TryFindLineMatching(file, implRegex, out int foundLine))
                    {
                        resolvedPath = file;
                        lineNumber = foundLine;
                        return true;
                    }
                }
            }

            if (candidateFiles.Count > 0)
            {
                resolvedPath = candidateFiles[0];
                lineNumber = 1;
                return true;
            }
            return false;
        }

        private static bool TryFindLineMatching(string fullPath, Regex regex, out int lineNumber)
        {
            lineNumber = 1;
            try
            {
                string[] lines = File.ReadAllLines(fullPath, Utf8);
                for (int i = 0; i < lines.Length; i++)
                {
                    if (regex.IsMatch(lines[i]))
                    {
                        lineNumber = i + 1;
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore transient I/O errors while file is being edited.
            }
            return false;
        }

        internal static void ComputeLineColFromUtf8ByteOffset(
            byte[] utf8Bytes,
            int byteOffset,
            out int line,
            out int column)
        {
            int clamped = Math.Max(0, Math.Min(byteOffset, utf8Bytes.Length));
            line = 1;
            int lineStartByte = 0;
            for (int i = 0; i < clamped; i++)
            {
                if (utf8Bytes[i] == (byte)'\n')
                {
                    line++;
                    lineStartByte = i + 1;
                }
            }

            // Column is 1-based UTF-16/Unicode character count from start of the line.
            int charCount = Utf8.GetCharCount(utf8Bytes, lineStartByte, clamped - lineStartByte);
            column = charCount + 1;
        }

        private static string BuildSnippet(byte[] utf8Bytes, int line, int col, int endLine, int endCol)
        {
            string text = Utf8.GetString(utf8Bytes);
            string[] lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            if (line < 1 || line > lines.Length)
            {
                return string.Empty;
            }

            int startCtx = Math.Max(1, line - 1);
            int endCtx = Math.Min(lines.Length, line + 1);
            int gutterWidth = endCtx.ToString().Length;
            var sb = new StringBuilder(160);

            for (int ln = startCtx; ln <= endCtx; ln++)
            {
                string content = lines[ln - 1];
                sb.Append(' ').Append(ln.ToString().PadLeft(gutterWidth)).Append(" | ").AppendLine(content);
                if (ln == line)
                {
                    int caretStart = Math.Max(0, Math.Min(col - 1, content.Length));
                    int caretLen = endLine == line
                        ? Math.Max(1, endCol - col)
                        : Math.Max(1, content.Length - caretStart);
                    caretLen = Math.Min(caretLen, Math.Max(1, content.Length - caretStart + 1));

                    sb.Append(' ').Append(' ', gutterWidth).Append(" | ");
                    for (int c = 0; c < caretStart; c++)
                    {
                        sb.Append(content[c] == '\t' ? '\t' : ' ');
                    }
                    sb.Append('^', caretLen).AppendLine();
                }
            }
            return sb.ToString().TrimEnd();
        }

        internal static string ResolveFullPath(string projectRoot, string sourceName)
        {
            string normalized = sourceName.Trim();
            if (Path.IsPathRooted(normalized))
            {
                return Path.GetFullPath(normalized);
            }
            string assetResolved = RilsProjectManifest.ResolveAssetFullPath(normalized);
            if (!string.IsNullOrEmpty(assetResolved))
            {
                return assetResolved;
            }
            return Path.GetFullPath(Path.Combine(projectRoot, normalized));
        }

        internal static string ToAssetRelativePath(string projectRoot, string fullPath)
        {
            string normRoot = projectRoot.Replace('\\', '/').TrimEnd('/') + "/";
            string normFull = fullPath.Replace('\\', '/');
            if (normFull.StartsWith(normRoot, StringComparison.OrdinalIgnoreCase))
            {
                return normFull.Substring(normRoot.Length);
            }
            return string.Empty;
        }
    }
}
