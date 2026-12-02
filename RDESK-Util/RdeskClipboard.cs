namespace RDESK_Util;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

public enum RdeskClipboardKind : byte
{
    Text = 1,
    ImagePng = 2,
    Files = 3
}

public sealed record RdeskClipboardFile(string Name, byte[] Content);

public sealed record RdeskClipboardItem(RdeskClipboardKind Kind, byte[] Data);

public sealed class RdeskClipboardSnapshot
{
    public RdeskClipboardSnapshot(uint id, IReadOnlyList<RdeskClipboardItem> items)
    {
        Id = id;
        Items = items;
    }

    public uint Id { get; set; }
    public IReadOnlyList<RdeskClipboardItem> Items { get; }

    public RdeskClipboardItem? Get(RdeskClipboardKind kind)
    {
        foreach (RdeskClipboardItem item in Items)
        {
            if (item.Kind == kind)
                return item;
        }
        return null;
    }

    /// <summary>
    /// Stable content hash used to avoid echoing a clipboard change back to its
    /// origin. The snapshot id is deliberately excluded.
    /// </summary>
    public string Fingerprint()
    {
        var sb = new StringBuilder();
        foreach (RdeskClipboardItem item in Items)
        {
            int sample = Math.Min(item.Data.Length, 4096);
            byte[] hash = SHA256.HashData(item.Data.AsSpan(0, sample));
            sb.Append((byte)item.Kind).Append(':').Append(item.Data.Length).Append(':')
              .Append(Convert.ToHexString(hash)).Append('|');
        }
        return sb.ToString();
    }
}

/// <summary>
/// Wire format for a clipboard snapshot. Every snapshot is a self-contained
/// push so text, images and files travel together over the existing TCP link.
/// </summary>
internal static class RdeskClipboardCodec
{
    internal static byte[] Write(RdeskClipboardSnapshot snapshot)
    {
        int total = 8;
        foreach (RdeskClipboardItem item in snapshot.Items)
            total += 5 + item.Data.Length;

        byte[] result = new byte[total];
        Span<byte> dst = result;
        BinaryPrimitives.WriteUInt32LittleEndian(dst[0..4], snapshot.Id);
        BinaryPrimitives.WriteUInt32LittleEndian(dst[4..8], (uint)snapshot.Items.Count);

        int offset = 8;
        foreach (RdeskClipboardItem item in snapshot.Items)
        {
            dst[offset] = (byte)item.Kind;
            BinaryPrimitives.WriteInt32LittleEndian(dst[(offset + 1)..(offset + 5)], item.Data.Length);
            item.Data.CopyTo(dst[(offset + 5)..]);
            offset += 5 + item.Data.Length;
        }
        return result;
    }

    internal static bool TryRead(ReadOnlySpan<byte> src, out RdeskClipboardSnapshot snapshot)
    {
        snapshot = null!;
        if (src.Length < 8) return false;

        uint id = BinaryPrimitives.ReadUInt32LittleEndian(src[0..4]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(src[4..8]);
        if (count == 0 || count > 16) return false;

        var items = new List<RdeskClipboardItem>((int)count);
        ReadOnlySpan<byte> rest = src[8..];
        for (uint i = 0; i < count; i++)
        {
            if (rest.Length < 5) return false;
            var kind = (RdeskClipboardKind)rest[0];
            int len = BinaryPrimitives.ReadInt32LittleEndian(rest[1..5]);
            if (len < 0 || len > RdeskProtocol.MaxClipboardBytes || rest.Length < 5 + len)
                return false;

            items.Add(new RdeskClipboardItem(kind, rest.Slice(5, len).ToArray()));
            rest = rest[(5 + len)..];
        }

        snapshot = new RdeskClipboardSnapshot(id, items);
        return true;
    }

    internal static byte[] WriteFiles(IReadOnlyList<RdeskClipboardFile> files)
    {
        int total = 4;
        foreach (RdeskClipboardFile file in files)
            total += 8 + Encoding.UTF8.GetByteCount(file.Name) + file.Content.Length;

        byte[] result = new byte[total];
        Span<byte> dst = result;
        BinaryPrimitives.WriteInt32LittleEndian(dst[0..4], files.Count);

        int offset = 4;
        foreach (RdeskClipboardFile file in files)
        {
            byte[] name = Encoding.UTF8.GetBytes(file.Name);
            BinaryPrimitives.WriteInt32LittleEndian(dst[offset..(offset + 4)], name.Length);
            name.CopyTo(dst[(offset + 4)..]);
            offset += 4 + name.Length;

            BinaryPrimitives.WriteInt32LittleEndian(dst[offset..(offset + 4)], file.Content.Length);
            offset += 4;
            file.Content.CopyTo(dst[offset..]);
            offset += file.Content.Length;
        }
        return result;
    }

    internal static bool TryReadFiles(ReadOnlySpan<byte> src, out List<RdeskClipboardFile> files)
    {
        files = new List<RdeskClipboardFile>();
        if (src.Length < 4) return false;

        int count = BinaryPrimitives.ReadInt32LittleEndian(src[0..4]);
        if (count <= 0 || count > 256) return false;

        ReadOnlySpan<byte> rest = src[4..];
        for (int i = 0; i < count; i++)
        {
            if (rest.Length < 4) return false;
            int nameLen = BinaryPrimitives.ReadInt32LittleEndian(rest[0..4]);
            if (nameLen <= 0 || nameLen > 1024 || rest.Length < 4 + nameLen) return false;

            string name = Encoding.UTF8.GetString(rest.Slice(4, nameLen));
            rest = rest[(4 + nameLen)..];

            if (rest.Length < 4) return false;
            int dataLen = BinaryPrimitives.ReadInt32LittleEndian(rest[0..4]);
            if (dataLen < 0 || dataLen > RdeskProtocol.MaxClipboardBytes || rest.Length < 4 + dataLen)
                return false;

            files.Add(new RdeskClipboardFile(name, rest.Slice(4, dataLen).ToArray()));
            rest = rest[(4 + dataLen)..];
        }
        return true;
    }
}
