using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace TeleHub.Core.Sessions;

internal sealed record TelethonSessionData(
    int DcId,
    string ServerAddress,
    int Port,
    byte[] AuthKey,
    int Version,
    long EntitySelfUserId);

/// <summary>
/// 纯托管 SQLite 3 B-Tree 解析器：兼容 Telethon v6/v7/v8 会话结构，动态查找 sqlite_master 根页并支持溢出页，
/// 不依赖原生 sqlite3 动态库，保证 NativeAOT 编译安全。
/// </summary>
internal static class ManagedSqliteSessionReader
{
    public static bool LooksLikeSqlite(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 100 && bytes[..15].SequenceEqual("SQLite format 3"u8);

    public static bool TryRead(ReadOnlySpan<byte> db, out TelethonSessionData? data, out string? error)
    {
        data = null;
        if (!LooksLikeSqlite(db))
        {
            error = "不是有效的 SQLite format 3 会话文件";
            return false;
        }

        int pageSize = BinaryPrimitives.ReadUInt16BigEndian(db.Slice(16, 2));
        if (pageSize == 1)
        {
            pageSize = 65536;
        }

        if (pageSize < 512 || (pageSize & (pageSize - 1)) != 0 || db.Length < pageSize)
        {
            error = "SQLite 页大小无效或文件已截断";
            return false;
        }

        var reservedBytes = db[20];
        var usableSize = pageSize - reservedBytes;
        if (usableSize < 480)
        {
            error = "SQLite 可用页空间无效";
            return false;
        }

        var masterRows = new List<(long RowId, List<object?> Cols)>();
        ReadTableBTree(db, pageNumber: 1, pageSize, usableSize, masterRows, new HashSet<int>());

        var rootPages = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, cols) in masterRows)
        {
            if (cols.Count < 4)
            {
                continue;
            }

            if (cols[0] is string objType && string.Equals(objType, "table", StringComparison.OrdinalIgnoreCase)
                && cols[1] is string tableName && TryAsInt(cols[3], out var rootPage) && rootPage > 0)
            {
                rootPages[tableName] = rootPage;
            }
        }

        if (!rootPages.TryGetValue("sessions", out var sessionsRoot))
        {
            error = "SQLite 会话缺少 sessions 表";
            return false;
        }

        var version = 7;
        if (rootPages.TryGetValue("version", out var versionRoot))
        {
            var versionRows = new List<(long RowId, List<object?> Cols)>();
            ReadTableBTree(db, versionRoot, pageSize, usableSize, versionRows, new HashSet<int>());
            if (versionRows.Count > 0 && versionRows[0].Cols.Count > 0 && TryAsInt(versionRows[0].Cols[0], out var parsedVer))
            {
                version = parsedVer;
            }
        }

        var sessionRows = new List<(long RowId, List<object?> Cols)>();
        ReadTableBTree(db, sessionsRoot, pageSize, usableSize, sessionRows, new HashSet<int>());
        if (sessionRows.Count == 0)
        {
            error = "sessions 表为空，不包含有效授权密钥";
            return false;
        }

        var firstCols = sessionRows[0].Cols;
        var dcId = firstCols.Count > 0 && TryAsInt(firstCols[0], out var parsedDc)
            ? parsedDc
            : (int)sessionRows[0].RowId;
        var serverAddress = firstCols.Count > 1 && firstCols[1] is string ip ? ip : "";
        var port = firstCols.Count > 2 && TryAsInt(firstCols[2], out var parsedPort) ? parsedPort : 443;
        var authKey = firstCols.Count > 3 ? firstCols[3] as byte[] : null;
        if (dcId <= 0 || authKey is not { Length: 256 })
        {
            error = $"sessions 表缺少有效 dc_id ({dcId}) 或 256 字节 auth_key";
            return false;
        }

        long entitySelfUserId = 0;
        if (rootPages.TryGetValue("entities", out var entitiesRoot))
        {
            var entityRows = new List<(long RowId, List<object?> Cols)>();
            ReadTableBTree(db, entitiesRoot, pageSize, usableSize, entityRows, new HashSet<int>());
            foreach (var (rowId, cols) in entityRows)
            {
                var id = cols.Count > 0 && TryAsLong(cols[0], out var explicitId) ? explicitId : rowId;
                if (id == 0 && cols.Count > 1 && TryAsLong(cols[1], out var hashUid) && hashUid > 0)
                {
                    entitySelfUserId = hashUid;
                    break;
                }
            }
        }

        error = null;
        data = new TelethonSessionData(dcId, serverAddress, port, authKey, version, entitySelfUserId);
        return true;
    }

    private static void ReadTableBTree(
        ReadOnlySpan<byte> db,
        int pageNumber,
        int pageSize,
        int usableSize,
        List<(long RowId, List<object?> Cols)> target,
        HashSet<int> visited)
    {
        if (pageNumber <= 0 || !visited.Add(pageNumber))
        {
            return;
        }

        var pageOffset = (pageNumber - 1) * pageSize;
        var hdrOffset = pageNumber == 1 ? 100 : 0;
        if (pageOffset < 0 || pageOffset + pageSize > db.Length || hdrOffset + 12 > usableSize)
        {
            return;
        }

        var page = db.Slice(pageOffset, pageSize);
        var pageType = page[hdrOffset];
        var cellCount = BinaryPrimitives.ReadUInt16BigEndian(page.Slice(hdrOffset + 3, 2));

        if (pageType == 0x05)
        {
            // Table B-Tree 内部页：依次遍历左侧子页以及最右子页
            var ptrArrayOffset = hdrOffset + 12;
            for (var i = 0; i < cellCount; i++)
            {
                if (ptrArrayOffset + (i + 1) * 2 > usableSize)
                {
                    break;
                }

                var cellOffset = BinaryPrimitives.ReadUInt16BigEndian(page.Slice(ptrArrayOffset + i * 2, 2));
                if (cellOffset + 4 > usableSize)
                {
                    continue;
                }

                var leftChild = BinaryPrimitives.ReadInt32BigEndian(page.Slice(cellOffset, 4));
                ReadTableBTree(db, leftChild, pageSize, usableSize, target, visited);
            }

            var rightMostChild = BinaryPrimitives.ReadInt32BigEndian(page.Slice(hdrOffset + 8, 4));
            ReadTableBTree(db, rightMostChild, pageSize, usableSize, target, visited);
            return;
        }

        if (pageType != 0x0d)
        {
            return;
        }

        var leafPtrOffset = hdrOffset + 8;
        var maxLocal = usableSize - 35;
        var minLocal = ((usableSize - 12) * 32 / 255) - 23;

        for (var i = 0; i < cellCount; i++)
        {
            if (leafPtrOffset + (i + 1) * 2 > usableSize)
            {
                break;
            }

            var cellOffset = BinaryPrimitives.ReadUInt16BigEndian(page.Slice(leafPtrOffset + i * 2, 2));
            if (cellOffset == 0 || cellOffset >= usableSize)
            {
                continue;
            }

            var cursor = (int)cellOffset;
            if (!TryReadVarint(page[..usableSize], ref cursor, out var payloadLenUlong)
                || !TryReadVarint(page[..usableSize], ref cursor, out var rowIdUlong))
            {
                continue;
            }

            if (payloadLenUlong == 0 || payloadLenUlong > 4 * 1024 * 1024)
            {
                continue;
            }

            var payloadLen = (int)payloadLenUlong;
            if (payloadLen <= maxLocal)
            {
                if (cursor + payloadLen > usableSize)
                {
                    continue;
                }

                if (TryParseRecord(page.Slice(cursor, payloadLen), out var cols))
                {
                    target.Add(((long)rowIdUlong, cols));
                }

                continue;
            }

            var rented = ArrayPool<byte>.Shared.Rent(payloadLen);
            try
            {
                if (!TryReadOverflowPayload(db, page, cursor, payloadLen, pageSize, usableSize, maxLocal, minLocal, rented))
                {
                    continue;
                }

                if (TryParseRecord(rented.AsSpan(0, payloadLen), out var cols))
                {
                    target.Add(((long)rowIdUlong, cols));
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private static bool TryReadOverflowPayload(
        ReadOnlySpan<byte> db,
        ReadOnlySpan<byte> page,
        int cellPayloadStart,
        int payloadLen,
        int pageSize,
        int usableSize,
        int maxLocal,
        int minLocal,
        byte[] output)
    {
        var k = minLocal + ((payloadLen - minLocal) % (usableSize - 4));
        var localLen = k <= maxLocal ? k : minLocal;
        if (localLen <= 0 || cellPayloadStart + localLen + 4 > usableSize)
        {
            return false;
        }

        page.Slice(cellPayloadStart, localLen).CopyTo(output);
        var written = localLen;
        var nextPage = BinaryPrimitives.ReadInt32BigEndian(page.Slice(cellPayloadStart + localLen, 4));
        var safety = 0;

        while (nextPage > 0 && written < payloadLen && safety++ < 4096)
        {
            var nextOffset = (nextPage - 1) * pageSize;
            if (nextOffset < 0 || nextOffset + usableSize > db.Length)
            {
                return false;
            }

            var overflowPage = db.Slice(nextOffset, usableSize);
            var chunk = Math.Min(usableSize - 4, payloadLen - written);
            overflowPage.Slice(4, chunk).CopyTo(output.AsSpan(written));
            written += chunk;
            nextPage = BinaryPrimitives.ReadInt32BigEndian(overflowPage.Slice(0, 4));
        }

        return written == payloadLen;
    }

    private static bool TryParseRecord(ReadOnlySpan<byte> record, out List<object?> cols)
    {
        cols = [];
        var cursor = 0;
        if (!TryReadVarint(record, ref cursor, out var headerLenUlong))
        {
            return false;
        }

        var headerEnd = Math.Min(record.Length, (int)headerLenUlong);
        var serialTypes = new List<ulong>();
        while (cursor < headerEnd)
        {
            if (!TryReadVarint(record, ref cursor, out var st))
            {
                return false;
            }

            serialTypes.Add(st);
        }

        cursor = headerEnd;
        foreach (var st in serialTypes)
        {
            cols.Add(ReadColumnBySerialType(record, ref cursor, record.Length, st));
        }

        return true;
    }

    private static object? ReadColumnBySerialType(ReadOnlySpan<byte> buf, ref int cursor, int limit, ulong st)
    {
        switch (st)
        {
            case 0:
                return null;
            case 8:
                return 0L;
            case 9:
                return 1L;
            case 1:
                if (cursor + 1 > limit)
                {
                    return null;
                }

                return (long)(sbyte)buf[cursor++];
            case 2:
                if (cursor + 2 > limit)
                {
                    return null;
                }

                var v2 = BinaryPrimitives.ReadInt16BigEndian(buf.Slice(cursor, 2));
                cursor += 2;
                return (long)v2;
            case 3:
                if (cursor + 3 > limit)
                {
                    return null;
                }

                var v3 = (buf[cursor] << 16) | (buf[cursor + 1] << 8) | buf[cursor + 2];
                if ((v3 & 0x800000) != 0)
                {
                    v3 |= unchecked((int)0xff000000);
                }

                cursor += 3;
                return (long)v3;
            case 4:
                if (cursor + 4 > limit)
                {
                    return null;
                }

                var v4 = BinaryPrimitives.ReadInt32BigEndian(buf.Slice(cursor, 4));
                cursor += 4;
                return (long)v4;
            case 5:
                if (cursor + 6 > limit)
                {
                    return null;
                }

                long v5 = 0;
                for (var i = 0; i < 6; i++)
                {
                    v5 = (v5 << 8) | buf[cursor + i];
                }

                if ((v5 & 0x800000000000L) != 0)
                {
                    v5 |= unchecked((long)0xffff000000000000UL);
                }

                cursor += 6;
                return v5;
            case 6:
                if (cursor + 8 > limit)
                {
                    return null;
                }

                var v6 = BinaryPrimitives.ReadInt64BigEndian(buf.Slice(cursor, 8));
                cursor += 8;
                return v6;
            case 7:
                if (cursor + 8 > limit)
                {
                    return null;
                }

                var f8 = BinaryPrimitives.ReadDoubleBigEndian(buf.Slice(cursor, 8));
                cursor += 8;
                return f8;
            default:
                if (st >= 12 && (st & 1) == 0)
                {
                    var blobLen = (int)((st - 12) / 2);
                    if (cursor + blobLen > limit)
                    {
                        return null;
                    }

                    var blob = buf.Slice(cursor, blobLen).ToArray();
                    cursor += blobLen;
                    return blob;
                }

                if (st >= 13 && (st & 1) == 1)
                {
                    var strLen = (int)((st - 13) / 2);
                    if (cursor + strLen > limit)
                    {
                        return null;
                    }

                    var str = Encoding.UTF8.GetString(buf.Slice(cursor, strLen));
                    cursor += strLen;
                    return str;
                }

                return null;
        }
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> buf, ref int cursor, out ulong value)
    {
        value = 0;
        for (var i = 0; i < 9; i++)
        {
            if (cursor >= buf.Length)
            {
                return false;
            }

            var b = buf[cursor++];
            if (i == 8)
            {
                value = (value << 8) | b;
                return true;
            }

            value = (value << 7) | (byte)(b & 0x7f);
            if ((b & 0x80) == 0)
            {
                return true;
            }
        }

        return true;
    }

    private static bool TryAsInt(object? obj, out int value)
    {
        if (obj is long l && l is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryAsLong(object? obj, out long value)
    {
        if (obj is long l)
        {
            value = l;
            return true;
        }

        value = 0;
        return false;
    }
}
