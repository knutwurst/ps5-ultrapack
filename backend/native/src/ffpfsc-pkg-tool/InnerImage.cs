// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2024-2026 Knutwurst, https://github.com/knutwurst/ps5-ultrapack
// Additional terms under section 7 of the GPL apply, see the NOTICE file.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using LibUltraPkg.PFS;
using LibUltraPkg.PFS.Compression;
using LibUltraPkg.PKG;
using LibUltraPkg.Util;

namespace PkgTool;

// random access to the inner PFS; the library would decode 100 GB twice to list 1 MB of tree
internal sealed class InnerImage : IDisposable
{
    public const int OuterBlockSize = 65536;

    readonly FileStream _fs;
    readonly IMemoryReader _outerReader;
    readonly IMemoryReader _imageView;
    readonly StreamWrapper _pfsImage;
    readonly NapsLayoutDocument _layout;
    readonly ProsperoNapsPlan _plan;
    readonly NapsBlockReader _blocks;

    public string PackagePath { get; }
    public long LogicalSize => _plan.UncompressedSize;
    public long SuperblockOffset { get; }
    public PfsReader Pfs { get; }
    public int RangeCalls => _blocks.RangeCalls;
    public long RangeBytes => _blocks.RangeBytes;
    public NapsLayoutDocument Layout => _layout;
    public ProsperoNapsPlan Plan => _plan;
    readonly object _storedGate = new();

    public InnerImage(string packagePath, string passcode, int cacheBlockSize = 1 << 20, int cacheBlocks = 32, bool verifyBlocks = true)
    {
        PackagePath = packagePath;
        _fs = File.OpenRead(packagePath);
        try
        {
            var pkg = ProsperoPkgReader.Read(_fs);
            var map = ProsperoPackageArchive.Inspect(_fs);
            if (pkg.Fih == null || map.OuterSuperblockIndex < 0)
                throw new InvalidDataException("package is not a finalized image (no FIH header) — it has no inner PFS to read.");
            var header = pkg.Header ?? throw new InvalidDataException("package has no CNT header.");
            if (map.OuterPfsSize <= 0 || map.OuterPfsSize % OuterBlockSize != 0)
                throw new InvalidDataException("outer PFS is empty or not 64 KiB aligned.");
            long blockCountL = map.OuterPfsSize / OuterBlockSize;
            if (blockCountL > int.MaxValue) throw new InvalidDataException("outer PFS block count exceeds Int32.");
            int blockCount = (int)blockCountL;

            // outer superblock: mode and seed tell plaintext/no-auth from encrypted
            var sb = new byte[OuterBlockSize];
            _fs.Position = map.OuterPfsOffset + (long)map.OuterSuperblockIndex * OuterBlockSize;
            _fs.ReadExactly(sb);
            ushort mode = BinaryPrimitives.ReadUInt16LittleEndian(sb.AsSpan(28, 2));
            const ushort ExpectedMode = 0x000D; // Signed | Encrypted | UnknownFlagAlwaysSet
            if (mode != ExpectedMode)
                throw new InvalidDataException($"unsupported outer PFS mode 0x{mode:X4}; expected 0x000D.");
            var icv = sb.AsSpan(896, 32);
            if (!ProsperoOuterPfsSignature.ComputeSuperblockIcv(sb).AsSpan().SequenceEqual(icv))
                throw new InvalidDataException("outer PFS superblock ICV mismatch — the package is damaged.");
            var seed = sb.AsSpan(880, 16).ToArray();

            if (seed.AsSpan().SequenceEqual(ProsperoOuterPfsBuilder.PlaintextNoAuthSeedMarker))
            {
                _outerReader = new LibUltraPkg.Util.StreamReader(new SubStream(_fs, map.OuterPfsOffset, map.OuterPfsSize), 0);
            }
            else
            {
                var (tweakKey, dataKey) = ProsperoPfsKeys.DeriveImageEncryptionKeys(
                    ProsperoPfsKeys.DeriveEkpfs(header.ContentId, passcode), seed);
                int innerBlocks = checked((int)pkg.Fih.InnerImageBlockCount);
                if (innerBlocks > map.OuterSuperblockIndex)
                    throw new InvalidDataException("FIH inner-image block count crosses the outer superblock.");
                var kinds = new ProsperoOuterBlockKind[blockCount];
                Array.Fill(kinds, ProsperoOuterBlockKind.Signed);
                for (int i = 0; i < innerBlocks; i++) kinds[i] = ProsperoOuterBlockKind.Data;
                kinds[map.OuterSuperblockIndex] = ProsperoOuterBlockKind.Plaintext;
                _outerReader = new ProsperoOuterPfsDecryptReader(_fs, map.OuterPfsSize, tweakKey, dataKey, kinds,
                                                                 OuterBlockSize, map.OuterPfsOffset);
            }
            // every outer block is checked against imagedigs.dat the first time it is read
            if (verifyBlocks && ProsperoOuterBlockVerifier.Open(packagePath, passcode) is { } verifier)
                _outerReader = new VerifiedOuterReader(_outerReader, verifier, map.OuterPfsSize);

            PfsReader outer;
            try
            {
                outer = new PfsReader(_outerReader, 0, null, null, null,
                                      (long)map.OuterSuperblockIndex * OuterBlockSize, encryptedDataAlreadyDecrypted: true);
            }
            catch (Exception ex)
            {
                throw new InvalidDataException("outer PFS did not parse (" + ex.Message + ") — wrong --passcode?", ex);
            }
            var imageFile = FindOuterFile(outer, "pfs_image.dat");
            var layoutFile = FindOuterFile(outer, ProsperoNapsLayout.FileName);
            _layout = ProsperoNapsLayout.Parse(layoutFile.ReadAllBytes());
            _plan = ProsperoNapsImage.BuildPlan(_layout);
            _imageView = imageFile.GetView();
            _pfsImage = new StreamWrapper(_imageView, imageFile.size);
            _blocks = new NapsBlockReader(_pfsImage, _layout, _plan, cacheBlockSize, cacheBlocks);

            SuperblockOffset = LocateInnerSuperblock();
            if (SuperblockOffset < 0)
                throw new InvalidDataException("the NAPS logical stream does not contain an inner PPR-PFS superblock.");
            Pfs = new PfsReader(_blocks, 0, null, null, null, SuperblockOffset, encryptedDataAlreadyDecrypted: true);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    static PfsReader.File FindOuterFile(PfsReader pfs, string name)
        => pfs.GetAllFiles().FirstOrDefault(f => string.Equals(Path.GetFileName(f.FullName), name, StringComparison.Ordinal))
           ?? throw new InvalidDataException("outer PFS does not contain " + name + ".");

    // the library scans forward and our images are data-first, so try the cheap spots first
    long LocateInnerSuperblock()
    {
        long total = _plan.UncompressedSize;
        var probe = new byte[12];
        bool Hit(long off)
        {
            if (off < 0 || off % OuterBlockSize != 0 || off + probe.Length > total) return false;
            _blocks.Read(off, probe, 0, probe.Length);
            return IsSuperblock(probe);
        }
        var tried = new HashSet<long>();
        bool Try(long off) => tried.Add(off) && Hit(off);

        // 1. data-first: metadata is the last NAPS file, superblock at its start
        foreach (var f in _plan.Files.Reverse().Take(8))
            if (Try(f.UncompressedOffset)) return f.UncompressedOffset;
        // 2. metadata-first
        if (Try(0)) return 0;
        // 3. backwards from the end (bounded), then the library's forward scan
        long lastBlock = (total / OuterBlockSize - 1) * OuterBlockSize;
        long backLimit = Math.Max(0, lastBlock - 4096L * OuterBlockSize); // 256 MiB
        for (long off = lastBlock; off >= backLimit; off -= OuterBlockSize)
            if (Try(off)) return off;
        Console.Error.WriteLine("[warn] inner superblock not at a NAPS file boundary — falling back to a full forward scan.");
        for (long off = 0; off + OuterBlockSize <= total; off += OuterBlockSize)
            if (Try(off)) return off;
        return -1;
    }

    static bool IsSuperblock(ReadOnlySpan<byte> b)
        => BinaryPrimitives.ReadUInt64LittleEndian(b) == 2 && b[8] == 0x0B && b[9] == 0x2A && b[10] == 0x33 && b[11] == 0x01;

    // relative to the user root, forward slashes, no leading slash
    public string RelativePath(PfsReader.Node node)
    {
        var uroot = Pfs.GetURoot();
        var parts = new List<string>();
        for (PfsReader.Node? n = node; n != null && !ReferenceEquals(n, uroot); n = n.parent)
            parts.Add(n.name);
        parts.Reverse();
        return string.Join('/', parts);
    }

    public IEnumerable<PfsReader.Dir> AllDirs()
    {
        var stack = new Stack<PfsReader.Dir>();
        stack.Push(Pfs.GetURoot());
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            foreach (var c in d.children)
                if (c is PfsReader.Dir dd) { yield return dd; stack.Push(dd); }
        }
    }

    // contiguous plain files go through DecompressRange in 32 MiB chunks, never all in RAM
    public void CopyFile(PfsReader.File file, Stream dest, Action<long>? progress = null, int chunkSize = 32 << 20)
    {
        try { CopyFileCore(file, dest, progress, chunkSize); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"{RelativePath(file)}: {ex.Message}", ex); }
    }

    void CopyFileCore(PfsReader.File file, Stream dest, Action<long>? progress, int chunkSize)
    {
        bool compressed = file.flags.HasFlag(InodeFlags.compressed);
        if (compressed || file.blocks != null)
        {
            // legacy zlib inode or scattered extent: let the library do it
            file.CopyTo(dest, decompress: true);
            progress?.Invoke(file.size);
            return;
        }
        if (dest.CanSeek) dest.SetLength(file.size);
        long remaining = file.size, pos = file.offset;
        if (pos < 0 || pos + remaining > LogicalSize)
            throw new InvalidDataException($"file extent [0x{pos:X},+0x{remaining:X}) lies outside the logical image (0x{LogicalSize:X}).");
        while (remaining > 0)
        {
            int n = (int)Math.Min(remaining, chunkSize);
            var chunk = _blocks.DecompressRange(pos, n);
            dest.Write(chunk, 0, n);
            pos += n; remaining -= n;
            progress?.Invoke(n);
        }
    }

    // a range of one contiguous file, decoded block-wise; null for legacy zlib or scattered files
    public byte[]? ReadFileRange(PfsReader.File file, long offset, int length)
    {
        if (file.flags.HasFlag(InodeFlags.compressed) || file.blocks != null) return null;
        if (offset < 0 || length < 0 || offset + length > file.size) return null;
        return _blocks.DecompressRange(file.offset + offset, length);
    }

    // a logical range through the library's own decoder, for bytes no span of ours covers; threads share the stream
    public byte[] ReadRangeShared(long offset, int length)
    {
        lock (_storedGate) return ProsperoNapsImage.DecompressRange(_pfsImage, _layout, offset, length);
    }

    // the bytes of one span as pfs_image.dat holds them; several threads may ask
    public byte[] ReadStored(ProsperoNapsSpan span)
    {
        if (span.StoredOffset < 0 || span.CompressedLength < 0 || span.StoredOffset + span.CompressedLength > _pfsImage.Length)
            throw new InvalidDataException($"NAPS span {span.Index} lies outside pfs_image.dat.");
        var buf = new byte[span.CompressedLength];
        lock (_storedGate)
        {
            _pfsImage.Position = span.StoredOffset;
            _pfsImage.ReadExactly(buf);
        }
        return buf;
    }

    // several spans in one pass: sorted by place, neighbours read as one range, so a hard disk streams
    public byte[][] ReadStoredBatch(IReadOnlyList<ProsperoNapsSpan> spans)
    {
        const long Gap = 1 << 20;                 // a hole this small is read through rather than skipped
        const long MaxRun = 32L << 20;
        var result = new byte[spans.Count][];
        var order = Enumerable.Range(0, spans.Count).OrderBy(i => spans[i].StoredOffset).ToArray();
        foreach (var i in order)
        {
            var span = spans[i];
            if (span.StoredOffset < 0 || span.CompressedLength < 0 || span.StoredOffset + span.CompressedLength > _pfsImage.Length)
                throw new InvalidDataException($"NAPS span {span.Index} lies outside pfs_image.dat.");
        }
        int k = 0;
        lock (_storedGate)
        {
            while (k < order.Length)
            {
                long start = spans[order[k]].StoredOffset, end = start + spans[order[k]].CompressedLength;
                int j = k + 1;
                while (j < order.Length)
                {
                    var n = spans[order[j]];
                    if (n.StoredOffset > end + Gap || Math.Max(end, n.StoredOffset + n.CompressedLength) - start > MaxRun) break;
                    end = Math.Max(end, n.StoredOffset + n.CompressedLength);
                    j++;
                }
                var run = new byte[end - start];
                _pfsImage.Position = start;
                _pfsImage.ReadExactly(run);
                for (int m = k; m < j; m++)
                {
                    var sp = spans[order[m]];
                    result[order[m]] = run.AsSpan((int)(sp.StoredOffset - start), (int)sp.CompressedLength).ToArray();
                }
                k = j;
            }
        }
        return result;
    }

    public void Dispose()
    {
        _pfsImage?.Dispose();
        _imageView?.Dispose();
        _outerReader?.Dispose();
        _fs?.Dispose();
    }
}

// the library rebuilds the NAPS plan on every DecompressRange call; we build it once
internal sealed class NapsBlockReader : IMemoryReader
{
    readonly Stream _pfsImage;
    readonly NapsLayoutDocument _layout;
    readonly ProsperoNapsPlan _plan;
    readonly long _total;
    readonly int _blockSize;
    readonly int _capacity;
    readonly Dictionary<long, LinkedListNode<(long index, byte[] data)>> _map = new();
    readonly LinkedList<(long index, byte[] data)> _lru = new();

    static readonly Func<Stream, NapsLayoutDocument, ProsperoNapsSpan, byte[]>? s_decodeSpan = BindDecodeSpan();

    static Func<Stream, NapsLayoutDocument, ProsperoNapsSpan, byte[]>? BindDecodeSpan()
    {
        try
        {
            var m = typeof(ProsperoNapsImage).GetMethod("DecodeSpan", BindingFlags.NonPublic | BindingFlags.Static, null,
                                                        new[] { typeof(Stream), typeof(NapsLayoutDocument), typeof(ProsperoNapsSpan) }, null);
            if (m == null || m.ReturnType != typeof(byte[])) return null;
            return (Func<Stream, NapsLayoutDocument, ProsperoNapsSpan, byte[]>)Delegate.CreateDelegate(
                typeof(Func<Stream, NapsLayoutDocument, ProsperoNapsSpan, byte[]>), m);
        }
        catch { return null; }
    }

    public static bool UsesSpanDecoder => s_decodeSpan != null;

    // decodes one span from its stored bytes, deshuffled, with the library's own decoder
    public static byte[] DecodeStored(NapsLayoutDocument layout, ProsperoNapsSpan span, byte[] stored)
    {
        if (s_decodeSpan == null) throw new NotSupportedException("the library's NAPS span decoder is not available");
        return s_decodeSpan(new OneSpanStream(stored, span.StoredOffset), layout, span);
    }

    // a stream that holds only the bytes of one span, at their offset in pfs_image.dat
    sealed class OneSpanStream : Stream
    {
        readonly byte[] _b; readonly long _at; long _pos;
        public OneSpanStream(byte[] b, long at) { _b = b; _at = at; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _at + _b.Length;
        public override long Position { get => _pos; set => _pos = value; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            long rel = _pos - _at;
            if (rel < 0) throw new InvalidDataException("read before the span");
            int n = (int)Math.Max(0, Math.Min(count, _b.Length - rel));
            Buffer.BlockCopy(_b, (int)rel, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin)
            => _pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => Length + offset };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public int RangeCalls { get; private set; }
    public long RangeBytes { get; private set; }

    public NapsBlockReader(Stream pfsImage, NapsLayoutDocument layout, ProsperoNapsPlan plan, int blockSize, int capacity)
    {
        if (blockSize <= 0 || (blockSize & (blockSize - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(blockSize), "power of two required");
        _pfsImage = pfsImage; _layout = layout; _plan = plan; _total = plan.UncompressedSize; _blockSize = blockSize; _capacity = Math.Max(1, capacity);
    }

    public byte[] DecompressRange(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > _total) throw new EndOfStreamException("read past the end of the inner image.");
        RangeCalls++; RangeBytes += length;
        if (s_decodeSpan == null) return ProsperoNapsImage.DecompressRange(_pfsImage, _layout, offset, length);
        if (length == 0) return Array.Empty<byte>();

        // spans are sorted and contiguous (BuildPlan checks), so binary search works
        var spans = _plan.Spans;
        long end = offset + length;
        int lo = 0, hi = spans.Count - 1, first = spans.Count;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var s = spans[mid];
            if (s.UncompressedOffset + s.UncompressedLength > offset) { first = mid; hi = mid - 1; }
            else lo = mid + 1;
        }
        var result = new byte[length];
        int decoded = 0;
        for (int i = first; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.UncompressedOffset >= end) break;
            long from = Math.Max(offset, span.UncompressedOffset);
            long to = Math.Min(end, span.UncompressedOffset + span.UncompressedLength);
            if (from >= to) continue;
            var data = s_decodeSpan(_pfsImage, _layout, span);
            int n = (int)(to - from);
            Buffer.BlockCopy(data, (int)(from - span.UncompressedOffset), result, (int)(from - offset), n);
            decoded += n;
        }
        // small files packed into a shared block (continuations) have no span of their own: the library reads those
        if (decoded != length) return ProsperoNapsImage.DecompressRange(_pfsImage, _layout, offset, length);
        return result;
    }

    byte[] Block(long index)
    {
        if (_map.TryGetValue(index, out var node))
        {
            _lru.Remove(node); _lru.AddFirst(node);
            return node.Value.data;
        }
        long off = index * _blockSize;
        int len = (int)Math.Min(_blockSize, _total - off);
        var data = DecompressRange(off, len);
        node = new LinkedListNode<(long, byte[])>((index, data));
        _lru.AddFirst(node); _map[index] = node;
        while (_lru.Count > _capacity)
        {
            var last = _lru.Last!;
            _map.Remove(last.Value.index);
            _lru.RemoveLast();
        }
        return data;
    }

    public void Read(long pos, byte[] buf, int offset, int count)
    {
        ArgumentNullException.ThrowIfNull(buf);
        if (pos < 0 || offset < 0 || count < 0 || offset > buf.Length - count) throw new ArgumentOutOfRangeException(nameof(pos));
        if (count > 0 && pos + count > _total) throw new EndOfStreamException("read past the end of the inner image.");
        while (count > 0)
        {
            long index = pos / _blockSize;
            int inBlock = (int)(pos - index * _blockSize);
            var data = Block(index);
            int n = Math.Min(count, data.Length - inBlock);
            if (n <= 0) throw new EndOfStreamException("read reached a truncated inner block.");
            Buffer.BlockCopy(data, inBlock, buf, offset, n);
            pos += n; offset += n; count -= n;
        }
    }

    public void Dispose() { _map.Clear(); _lru.Clear(); }
}

// reads whole outer blocks, checks each against the package's block checksums once, then hands out the bytes
sealed class VerifiedOuterReader : IMemoryReader
{
    readonly IMemoryReader _inner;
    readonly ProsperoOuterBlockVerifier _verifier;
    readonly long _size;
    readonly object _gate = new();
    byte[] _buf = Array.Empty<byte>();

    public VerifiedOuterReader(IMemoryReader inner, ProsperoOuterBlockVerifier verifier, long size)
    {
        _inner = inner; _verifier = verifier; _size = size;
    }

    public void Read(long pos, byte[] buf, int offset, int count)
    {
        if (count <= 0) return;
        const int B = InnerImage.OuterBlockSize;
        long first = pos / B, last = (pos + count - 1) / B;
        long start = first * B, end = Math.Min((last + 1) * B, _size);
        if (end < pos + count) throw new InvalidDataException("read past the end of the outer image");
        int len = checked((int)(end - start));
        lock (_gate)
        {
            bool done = true;
            for (long b = first; b <= last && done; b++) done = _verifier.IsChecked((int)b);
            if (done)
            {
                _inner.Read(pos, buf, offset, count);
                return;
            }
            if (_buf.Length < len) _buf = new byte[len];
            _inner.Read(start, _buf, 0, len);
            for (long b = first; b <= last; b++)
                _verifier.Check((int)b, _buf.AsSpan((int)((b - first) * B), B));
            Buffer.BlockCopy(_buf, (int)(pos - start), buf, offset, count);
        }
    }

    public void Dispose() => _inner.Dispose();
}
