using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace GameDumper;

/// Unity's bundles are many blocks that were packed on their own, so they can be unpacked at the same time.
public static class UnityBundle
{
    /// "bytes" is the whole unpacked bundle, which can still be read when the bundle itself is closed.
    public static BundleFileInstance Open(AssetsManager am, string path, out byte[]? bytes)
    {
        bytes = null;
        if (am.BundleLookup.TryGetValue(AssetsManager.GetBundleLookupKey(path), out var known)) return known;
        MemoryStream? all = null; try { all = Unpack(path); } catch (Exception e) when (e is not OutOfMemoryException) { } // the library has its own way of reading it, and its own messages
        bytes = all?.GetBuffer(); return all == null ? am.LoadBundleFile(path, true) : am.LoadBundleFile(all, Path.GetFullPath(path), false);
    }

    /// The same bundle with nothing packed any more, or null when this isn't the way to read it.
    static MemoryStream? Unpack(string path)
    {
        using var f = File.OpenRead(path); var b = new AssetBundleFile(); b.Read(new AssetsFileReader(f)); if (b.Header?.Signature != "UnityFS" || !b.DataIsCompressed) return null;
        var h = b.Header; var fs = h.FileStreamHeader; var blocks = b.BlockAndDirInfo.BlockInfos; long size = blocks.Sum(x => (long)x.DecompressedSize), at = h.GetFileDataOffset();
        if (blocks.Any(x => x.GetCompressionType() is not (0 or 1 or 2 or 3)) || !Fast.On && blocks.Any(x => x.GetCompressionType() == 1)) return null;

        // The new beginning: the same header and list of files, but it says that the blocks are plain. The library writes it like that, too.
        var head = new MemoryStream(); var w = new AssetsFileWriter(head); bool pad = (fs.Flags & AssetBundleFSHeaderFlags.BlockInfoNeedPaddingAtStart) != 0;
        var nh = new AssetBundleHeader { Signature = h.Signature, Version = h.Version, GenerationVersion = h.GenerationVersion, EngineVersion = h.EngineVersion, FileStreamHeader = new AssetBundleFSHeader { CompressedSize = fs.DecompressedSize, DecompressedSize = fs.DecompressedSize, Flags = (AssetBundleFSHeaderFlags)(0x40 | (pad ? 0x200 : 0)) } };
        nh.FileStreamHeader.TotalFileSize = nh.GetFileDataOffset() + size; nh.Write(w); if (nh.Version >= 7) w.Align16();
        new AssetBundleBlockAndDirInfo { Hash = default, BlockInfos = blocks.Select(x => new AssetBundleBlockInfo { CompressedSize = x.DecompressedSize, DecompressedSize = x.DecompressedSize, Flags = (ushort)(x.Flags & ~0x3F) }).ToArray(), DirectoryInfos = b.BlockAndDirInfo.DirectoryInfos.Select(d => new AssetBundleDirectoryInfo { Offset = d.Offset, DecompressedSize = d.DecompressedSize, Flags = d.Flags, Name = d.Name }).ToList() }.Write(w);
        if (pad) w.Align16(); w.Flush(); if (head.Length + size > Array.MaxLength) return null;

        var o = GC.AllocateUninitializedArray<byte>((int)(head.Length + size)); head.GetBuffer().AsSpan(0, (int)head.Length).CopyTo(o); var from = new long[blocks.Length]; var to = new int[blocks.Length]; long p = at, q = head.Length;
        for (int i = 0; i < blocks.Length; i++) { from[i] = p; to[i] = (int)q; p += blocks[i].CompressedSize; q += blocks[i].DecompressedSize; }
        if (p > f.Length) return null; bool good = true;
        Parallel.For(0, blocks.Length, new ParallelOptions { MaxDegreeOfParallelism = Job.Threads }, (i, s) =>
        {
            var x = blocks[i]; var d = o.AsSpan(to[i], (int)x.DecompressedSize); int n = (int)x.CompressedSize, kind = x.GetCompressionType(); bool ok;
            if (kind == 0) ok = x.CompressedSize == x.DecompressedSize && Fill(f, d, from[i]);
            else
            {
                var c = System.Buffers.ArrayPool<byte>.Shared.Rent(n);
                try { var z = c.AsSpan(0, n); ok = Fill(f, z, from[i]) && (kind == 1 ? Fast.Lzma(z, d) : K4os.Compression.LZ4.LZ4Codec.Decode(z, d) == d.Length); } finally { System.Buffers.ArrayPool<byte>.Shared.Return(c); }
            }
            if (!ok) { Volatile.Write(ref good, false); s.Stop(); }
        });
        return good ? new MemoryStream(o, 0, o.Length, false, true) : null;
    }
    static bool Fill(FileStream f, Span<byte> d, long at) { while (d.Length > 0) { int n = RandomAccess.Read(f.SafeFileHandle, d, at); if (n <= 0) return false; d = d[n..]; at += n; } return true; }
}
