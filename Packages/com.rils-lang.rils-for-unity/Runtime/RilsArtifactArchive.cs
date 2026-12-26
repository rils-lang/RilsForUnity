#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Rils.Unity
{
    /// Statistics returned by `RilsArtifactArchive.Write`.
    public readonly struct RilsArtifactArchiveStats
    {
        public readonly int EntryCount;
        public readonly int TotalChunkRefs;
        public readonly int UniqueChunkCount;
        public readonly long RawBytes;
        public readonly long DeduplicatedUncompressedBytes;
        public readonly long ArchiveBytes;

        public RilsArtifactArchiveStats(
            int entryCount,
            int totalChunkRefs,
            int uniqueChunkCount,
            long rawBytes,
            long deduplicatedUncompressedBytes,
            long archiveBytes)
        {
            EntryCount = entryCount;
            TotalChunkRefs = totalChunkRefs;
            UniqueChunkCount = uniqueChunkCount;
            RawBytes = rawBytes;
            DeduplicatedUncompressedBytes = deduplicatedUncompressedBytes;
            ArchiveBytes = archiveBytes;
        }
    }

    /// Content-addressed, chunk-deduplicated, Deflate-compressed multi-crate artifact archive
    /// (`rils_bundle.rilspak`). Shared dependency bytecode across multiple entry crates is
    /// deduplicated automatically via FastCDC Gear rolling hashing and inflated lazily per crate.
    public static class RilsArtifactArchive
    {
        internal const string DefaultFileName = "rils_bundle.rilspak";
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RILSPK01");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private const int MinChunkSize = 1024;
        private const int MaxChunkSize = 16384;
        // 12-bit mask => ~4 KB average chunk size (balances cross-crate dedup with deflate ratio).
        private const ulong GearCutMask = 0x0000_0000_0000_0FFFUL;
        private static readonly ulong[] GearTable = BuildGearTable();

        private readonly struct ChunkHashKey : IEquatable<ChunkHashKey>
        {
            private readonly ulong _a;
            private readonly ulong _b;
            private readonly ulong _c;
            private readonly ulong _d;
            private readonly int _length;

            internal ChunkHashKey(byte[] sha256, int length)
            {
                _a = BitConverter.ToUInt64(sha256, 0);
                _b = BitConverter.ToUInt64(sha256, 8);
                _c = BitConverter.ToUInt64(sha256, 16);
                _d = BitConverter.ToUInt64(sha256, 24);
                _length = length;
            }

            public bool Equals(ChunkHashKey other) =>
                _length == other._length && _a == other._a && _b == other._b && _c == other._c && _d == other._d;

            public override bool Equals(object? obj) => obj is ChunkHashKey other && Equals(other);

            public override int GetHashCode() =>
                unchecked((int)(_a ^ (_a >> 32) ^ _b ^ (uint)_length));
        }

        private readonly struct StoredChunk
        {
            internal readonly int UncompressedLength;
            internal readonly byte[] Payload;
            internal readonly bool IsCompressed;

            internal StoredChunk(int uncompressedLength, byte[] payload, bool isCompressed)
            {
                UncompressedLength = uncompressedLength;
                Payload = payload;
                IsCompressed = isCompressed;
            }
        }

        public static RilsArtifactArchiveStats Write(
            string outputPath,
            IReadOnlyList<(string Key, byte[] Data)> entries)
        {
            if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentNullException(nameof(outputPath));
            if (entries == null) throw new ArgumentNullException(nameof(entries));

            var chunkIndexByHash = new Dictionary<ChunkHashKey, int>();
            var uniqueChunks = new List<StoredChunk>();
            var entryRecords = new List<(string Key, int TotalLength, int[] ChunkIndices)>(entries.Count);

            long rawBytes = 0;
            long dedupUncompressedBytes = 0;
            int totalChunkRefs = 0;

            using (var sha = SHA256.Create())
            {
                for (int e = 0; e < entries.Count; e++)
                {
                    string key = entries[e].Key;
                    byte[] data = entries[e].Data;
                    rawBytes += data.Length;

                    var refs = new List<int>();
                    int pos = 0;
                    while (pos < data.Length)
                    {
                        int chunkLen = NextChunkLength(data, pos);
                        byte[] hashBytes = sha.ComputeHash(data, pos, chunkLen);
                        var hashKey = new ChunkHashKey(hashBytes, chunkLen);
                        if (!chunkIndexByHash.TryGetValue(hashKey, out int chunkIdx))
                        {
                            byte[] compressed = CompressDeflate(data, pos, chunkLen);
                            bool useCompressed = compressed.Length < chunkLen;
                            byte[] payload;
                            if (useCompressed)
                            {
                                payload = compressed;
                            }
                            else
                            {
                                payload = new byte[chunkLen];
                                Buffer.BlockCopy(data, pos, payload, 0, chunkLen);
                            }
                            chunkIdx = uniqueChunks.Count;
                            uniqueChunks.Add(new StoredChunk(chunkLen, payload, useCompressed));
                            chunkIndexByHash[hashKey] = chunkIdx;
                            dedupUncompressedBytes += chunkLen;
                        }
                        refs.Add(chunkIdx);
                        totalChunkRefs++;
                        pos += chunkLen;
                    }

                    entryRecords.Add((key, data.Length, refs.ToArray()));
                }
            }

            string? dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            long archiveBytes;
            using (var stream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Utf8, leaveOpen: false))
            {
                // Header: Magic (8B) + chunkCount (4B) + entryCount (4B)
                writer.Write(Magic);
                writer.Write(uniqueChunks.Count);
                writer.Write(entryRecords.Count);

                // Compute payload start offset:
                // 16 + uniqueChunks.Count * 16 + entry table bytes
                var entryTableStream = new MemoryStream();
                using (var entryWriter = new BinaryWriter(entryTableStream, Utf8, leaveOpen: true))
                {
                    for (int i = 0; i < entryRecords.Count; i++)
                    {
                        byte[] keyBytes = Utf8.GetBytes(entryRecords[i].Key);
                        entryWriter.Write(checked((ushort)keyBytes.Length));
                        entryWriter.Write(keyBytes);
                        entryWriter.Write(entryRecords[i].TotalLength);
                        int[] refs = entryRecords[i].ChunkIndices;
                        entryWriter.Write(refs.Length);
                        for (int r = 0; r < refs.Length; r++)
                        {
                            entryWriter.Write(refs[r]);
                        }
                    }
                }
                byte[] entryTableBytes = entryTableStream.ToArray();

                long dataOffset = 16L + (long)uniqueChunks.Count * 16L + entryTableBytes.Length;
                for (int i = 0; i < uniqueChunks.Count; i++)
                {
                    StoredChunk chunk = uniqueChunks[i];
                    writer.Write(chunk.UncompressedLength);
                    // 0 means stored uncompressed (raw length == UncompressedLength).
                    writer.Write(chunk.IsCompressed ? chunk.Payload.Length : 0);
                    writer.Write(dataOffset);
                    dataOffset += chunk.Payload.Length;
                }

                writer.Write(entryTableBytes);

                for (int i = 0; i < uniqueChunks.Count; i++)
                {
                    writer.Write(uniqueChunks[i].Payload);
                }

                writer.Flush();
                archiveBytes = stream.Length;
            }

            return new RilsArtifactArchiveStats(
                entries.Count,
                totalChunkRefs,
                uniqueChunks.Count,
                rawBytes,
                dedupUncompressedBytes,
                archiveBytes);
        }

        private static int NextChunkLength(byte[] data, int start)
        {
            int remaining = data.Length - start;
            if (remaining <= MinChunkSize) return remaining;

            int limit = Math.Min(remaining, MaxChunkSize);
            ulong fp = 0;
            ulong[] gear = GearTable;
            int i = MinChunkSize;
            while (i < limit)
            {
                fp = (fp << 1) + gear[data[start + i]];
                if ((fp & GearCutMask) == 0)
                {
                    return i + 1;
                }
                i++;
            }
            return limit;
        }

        private static byte[] CompressDeflate(byte[] data, int offset, int length)
        {
            using var ms = new MemoryStream(length);
            using (var ds = new DeflateStream(ms, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            {
                ds.Write(data, offset, length);
            }
            return ms.ToArray();
        }

        private static ulong[] BuildGearTable()
        {
            // Deterministic SplitMix64 table for FastCDC rolling fingerprints.
            var table = new ulong[256];
            ulong state = 0x9E37_79B9_7F4A_7C15UL;
            for (int i = 0; i < 256; i++)
            {
                state += 0x9E37_79B9_7F4A_7C15UL;
                ulong z = state;
                z = (z ^ (z >> 30)) * 0xBF58_476D_1CE4_E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D0_49BB_1331_11EBUL;
                table[i] = z ^ (z >> 31);
            }
            return table;
        }
    }

    /// Lazy per-entry reader for `rils_bundle.rilspak`. Reads the TOC once and inflates
    /// only the chunks needed for each requested crate or host manifest.
    public sealed class RilsArtifactArchiveReader
    {
        private readonly struct ChunkMeta
        {
            internal readonly int UncompressedLength;
            internal readonly int CompressedLength;
            internal readonly long Offset;

            internal ChunkMeta(int uncompressedLength, int compressedLength, long offset)
            {
                UncompressedLength = uncompressedLength;
                CompressedLength = compressedLength;
                Offset = offset;
            }
        }

        private readonly struct EntryMeta
        {
            internal readonly int TotalLength;
            internal readonly int[] ChunkIndices;

            internal EntryMeta(int totalLength, int[] chunkIndices)
            {
                TotalLength = totalLength;
                ChunkIndices = chunkIndices;
            }
        }

        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("RILSPK01");
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly string _archivePath;
        private readonly ChunkMeta[] _chunks;
        private readonly Dictionary<string, EntryMeta> _entries;

        public RilsArtifactArchiveReader(string archivePath)
        {
            _archivePath = archivePath ?? throw new ArgumentNullException(nameof(archivePath));
            using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Utf8, leaveOpen: false);

            byte[] magic = reader.ReadBytes(8);
            if (magic.Length != 8)
                throw new InvalidDataException("Truncated Rils artifact archive header.");
            for (int i = 0; i < 8; i++)
            {
                if (magic[i] != Magic[i])
                    throw new InvalidDataException("Invalid Rils artifact archive magic.");
            }

            int chunkCount = reader.ReadInt32();
            int entryCount = reader.ReadInt32();
            if (chunkCount < 0 || entryCount < 0)
                throw new InvalidDataException("Invalid Rils artifact archive counts.");

            _chunks = new ChunkMeta[chunkCount];
            for (int i = 0; i < chunkCount; i++)
            {
                int uncompressedLen = reader.ReadInt32();
                int compressedLen = reader.ReadInt32();
                long offset = reader.ReadInt64();
                _chunks[i] = new ChunkMeta(uncompressedLen, compressedLen, offset);
            }

            _entries = new Dictionary<string, EntryMeta>(entryCount, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < entryCount; i++)
            {
                int keyLen = reader.ReadUInt16();
                byte[] keyBytes = reader.ReadBytes(keyLen);
                string key = Utf8.GetString(keyBytes);
                int totalLen = reader.ReadInt32();
                int refCount = reader.ReadInt32();
                var refs = new int[refCount];
                for (int r = 0; r < refCount; r++)
                {
                    refs[r] = reader.ReadInt32();
                }
                _entries[key] = new EntryMeta(totalLen, refs);
            }
        }

        public int EntryCount => _entries.Count;

        public int UniqueChunkCount => _chunks.Length;

        public byte[]? TryReadEntry(string key)
        {
            if (string.IsNullOrWhiteSpace(key) || !_entries.TryGetValue(key, out EntryMeta meta))
            {
                return null;
            }

            var result = new byte[meta.TotalLength];
            int writeOffset = 0;
            using var stream = new FileStream(_archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] compressedScratch = Array.Empty<byte>();

            for (int i = 0; i < meta.ChunkIndices.Length; i++)
            {
                ChunkMeta chunk = _chunks[meta.ChunkIndices[i]];
                stream.Position = chunk.Offset;
                if (chunk.CompressedLength == 0)
                {
                    ReadExact(stream, result, writeOffset, chunk.UncompressedLength);
                }
                else
                {
                    if (compressedScratch.Length < chunk.CompressedLength)
                    {
                        compressedScratch = new byte[chunk.CompressedLength];
                    }
                    ReadExact(stream, compressedScratch, 0, chunk.CompressedLength);
                    using var ms = new MemoryStream(compressedScratch, 0, chunk.CompressedLength, writable: false);
                    using var ds = new DeflateStream(ms, CompressionMode.Decompress, leaveOpen: false);
                    ReadExact(ds, result, writeOffset, chunk.UncompressedLength);
                }
                writeOffset += chunk.UncompressedLength;
            }

            return result;
        }

        private static void ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int remaining = count;
            while (remaining > 0)
            {
                int read = stream.Read(buffer, offset, remaining);
                if (read <= 0) throw new EndOfStreamException("Unexpected end of Rils artifact archive.");
                offset += read;
                remaining -= read;
            }
        }
    }
}
