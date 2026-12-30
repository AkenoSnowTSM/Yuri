using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Yuri.Storage;

/// <summary>
/// Минимальный read-only разбор файла SQLite для одноразовой миграции старой базы.
/// Поддерживает табличные B-деревья, overflow-страницы и текстовые/BLOB-значения.
/// </summary>
internal sealed class LegacySqliteReader
{
    private static readonly byte[] Magic = "SQLite format 3\0"u8.ToArray();

    private readonly byte[] _data;
    private readonly int _pageSize;
    private readonly int _usableSize;
    private readonly int _textEncoding;
    private readonly int _pageCount;

    public LegacySqliteReader(byte[] data)
    {
        if (data.Length < 100 || !data.AsSpan(0, 16).SequenceEqual(Magic))
            throw new InvalidDataException("Файл не является базой SQLite.");

        _data = data;
        var pageSize = ReadUInt16BE(16);
        _pageSize = pageSize == 1 ? 65536 : pageSize;
        if (_pageSize < 512 || _pageSize > 65536)
            throw new InvalidDataException("Некорректный размер страницы SQLite.");

        var reserved = data[20];
        _usableSize = _pageSize - reserved;
        if (_usableSize < 480)
            throw new InvalidDataException("Некорректный размер страницы SQLite.");

        var encoding = (int)ReadUInt32BE(56);
        _textEncoding = encoding is 1 or 2 or 3 ? encoding : 1;
        _pageCount = Math.Max(1, _data.Length / _pageSize);
    }

    public List<object?[]> ReadTable(string tableName)
    {
        var masterRows = ReadTableRows(1);
        var rootPage = 0;

        foreach (var row in masterRows)
        {
            if (row.Length < 4) continue;
            if (row[0] is not string type || !string.Equals(type, "table", StringComparison.OrdinalIgnoreCase))
                continue;
            if (row[1] is not string name || !string.Equals(name, tableName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (row[3] is long root && root > 0)
            {
                rootPage = (int)root;
                break;
            }
        }

        return rootPage > 0 ? ReadTableRows(rootPage) : new List<object?[]>();
    }

    private List<object?[]> ReadTableRows(int rootPage)
    {
        var rows = new List<object?[]>();
        var stack = new Stack<int>();
        var visited = new HashSet<int>();
        stack.Push(rootPage);

        while (stack.Count > 0)
        {
            var pageNumber = stack.Pop();
            if (pageNumber <= 0 || pageNumber > _pageCount || !visited.Add(pageNumber))
                continue;

            var pageStart = (pageNumber - 1) * _pageSize;
            if (pageStart < 0 || pageStart + _pageSize > _data.Length)
                continue;

            var headerOffset = pageNumber == 1 ? 100 : 0;
            if (pageStart + headerOffset + 8 > _data.Length)
                continue;

            var pageType = _data[pageStart + headerOffset];
            var cellCount = ReadUInt16BE(pageStart + headerOffset + 3);

            if (pageType == 0x05)
            {
                if (pageStart + headerOffset + 12 > _data.Length)
                    continue;

                var children = new List<int>(cellCount + 1);
                for (var i = 0; i < cellCount; i++)
                {
                    var pointerOffset = pageStart + headerOffset + 12 + i * 2;
                    if (pointerOffset + 2 > _data.Length) break;

                    var cellOffset = ReadUInt16BE(pointerOffset);
                    var cellStart = pageStart + cellOffset;
                    if (cellStart + 4 > _data.Length) continue;

                    children.Add((int)ReadUInt32BE(cellStart));
                }

                var rightMost = (int)ReadUInt32BE(pageStart + headerOffset + 8);
                children.Add(rightMost);

                for (var i = children.Count - 1; i >= 0; i--)
                    stack.Push(children[i]);
            }
            else if (pageType == 0x0D)
            {
                for (var i = 0; i < cellCount; i++)
                {
                    var pointerOffset = pageStart + headerOffset + 8 + i * 2;
                    if (pointerOffset + 2 > _data.Length) break;

                    var cellOffset = ReadUInt16BE(pointerOffset);
                    var cellStart = pageStart + cellOffset;
                    if (cellStart < pageStart || cellStart >= pageStart + _pageSize)
                        continue;

                    var row = ReadLeafCell(cellStart);
                    if (row is not null)
                        rows.Add(row);
                }
            }
        }

        return rows;
    }

    private object?[]? ReadLeafCell(int cellStart)
    {
        var (payloadSizeLong, payloadSizeLength) = ReadVarint(_data, cellStart);
        if (payloadSizeLong < 0 || payloadSizeLong > int.MaxValue)
            return null;

        var (rowId, rowIdLength) = ReadVarint(_data, cellStart + payloadSizeLength);
        var payloadStart = cellStart + payloadSizeLength + rowIdLength;
        if (payloadStart < 0 || payloadStart > _data.Length)
            return null;

        var payload = ReadPayload(payloadStart, (int)payloadSizeLong);
        var values = ParseRecord(payload);

        // В SQLite колонка INTEGER PRIMARY KEY хранится в записи как NULL,
        // а фактическое значение находится в rowid.
        if (values.Length > 0 && values[0] is null)
            values[0] = rowId;

        return values;
    }

    private byte[] ReadPayload(int payloadStart, int payloadSize)
    {
        var payload = new byte[payloadSize];
        if (payloadSize == 0) return payload;

        var usable = _usableSize;
        var maxLocal = usable - 35;
        var minLocal = ((usable - 12) * 32 / 255) - 23;
        if (minLocal < 0) minLocal = 0;

        int local;
        if (payloadSize <= maxLocal)
        {
            local = payloadSize;
        }
        else
        {
            var candidate = minLocal + (payloadSize - minLocal) % (usable - 4);
            local = candidate <= maxLocal ? candidate : minLocal;
        }

        var available = Math.Min(local, Math.Max(0, _data.Length - payloadStart));
        if (available > 0)
            Buffer.BlockCopy(_data, payloadStart, payload, 0, available);

        var copied = available;
        if (local < payloadSize)
        {
            var overflowOffset = payloadStart + local;
            if (overflowOffset + 4 > _data.Length)
                return payload;

            var overflowPage = (int)ReadUInt32BE(overflowOffset);
            var guard = 0;
            while (overflowPage > 0 && copied < payloadSize && guard++ < _pageCount + 1)
            {
                var pageStart = (overflowPage - 1) * _pageSize;
                if (pageStart < 0 || pageStart + 4 > _data.Length)
                    break;

                var nextPage = (int)ReadUInt32BE(pageStart);
                var chunk = Math.Min(usable - 4, payloadSize - copied);
                var sourceAvailable = Math.Min(chunk, Math.Max(0, _data.Length - (pageStart + 4)));
                if (sourceAvailable > 0)
                    Buffer.BlockCopy(_data, pageStart + 4, payload, copied, sourceAvailable);

                copied += sourceAvailable;
                if (sourceAvailable < chunk)
                    break;

                overflowPage = nextPage;
            }
        }

        return payload;
    }

    private object?[] ParseRecord(byte[] payload)
    {
        if (payload.Length == 0) return Array.Empty<object?>();

        var (headerSizeLong, headerSizeLength) = ReadVarint(payload, 0);
        var headerSize = (int)Math.Min(headerSizeLong, payload.Length);
        var pos = headerSizeLength;
        var serialTypes = new List<long>();

        while (pos < headerSize && pos < payload.Length)
        {
            var (serialType, length) = ReadVarint(payload, pos);
            serialTypes.Add(serialType);
            pos += length;
        }

        var dataPos = Math.Max(0, headerSize);
        var values = new object?[serialTypes.Count];

        for (var i = 0; i < serialTypes.Count; i++)
        {
            var serialType = serialTypes[i];
            switch (serialType)
            {
                case 0:
                    values[i] = null;
                    break;
                case 1:
                case 2:
                case 3:
                case 4:
                case 5:
                case 6:
                    values[i] = ReadSignedInteger(payload, ref dataPos, (int)serialType);
                    break;
                case 7:
                    if (dataPos + 8 <= payload.Length)
                    {
                        values[i] = BitConverter.Int64BitsToDouble(ReadInt64BE(payload, dataPos));
                        dataPos += 8;
                    }
                    break;
                case 8:
                    values[i] = 0L;
                    break;
                case 9:
                    values[i] = 1L;
                    break;
                default:
                    if (serialType >= 12 && serialType % 2 == 0)
                    {
                        var length = (int)((serialType - 12) / 2);
                        var blob = new byte[Math.Min(length, Math.Max(0, payload.Length - dataPos))];
                        if (blob.Length > 0)
                            Buffer.BlockCopy(payload, dataPos, blob, 0, blob.Length);
                        dataPos += length;
                        values[i] = blob;
                    }
                    else if (serialType >= 13 && serialType % 2 == 1)
                    {
                        var length = (int)((serialType - 13) / 2);
                        var available = Math.Min(length, Math.Max(0, payload.Length - dataPos));
                        var textBytes = new byte[Math.Max(0, available)];
                        if (available > 0)
                            Buffer.BlockCopy(payload, dataPos, textBytes, 0, available);
                        dataPos += length;
                        values[i] = DecodeText(textBytes);
                    }
                    else
                    {
                        values[i] = null;
                    }
                    break;
            }
        }

        return values;
    }

    private string DecodeText(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        return _textEncoding switch
        {
            2 => Encoding.Unicode.GetString(bytes),
            3 => Encoding.BigEndianUnicode.GetString(bytes),
            _ => Encoding.UTF8.GetString(bytes)
        };
    }

    private static long ReadSignedInteger(byte[] buffer, ref int position, int length)
    {
        if (position + length > buffer.Length)
        {
            position = buffer.Length;
            return 0;
        }

        long value = 0;
        for (var i = 0; i < length; i++)
            value = (value << 8) | buffer[position + i];

        position += length;

        if (length < 8)
        {
            var signBit = 1L << (length * 8 - 1);
            if ((value & signBit) != 0)
                value |= -1L << (length * 8);
        }

        return value;
    }

    private static (long Value, int Length) ReadVarint(byte[] buffer, int offset)
    {
        long value = 0;
        for (var i = 0; i < 8; i++)
        {
            if (offset + i >= buffer.Length)
                return (value, i + 1);

            var current = buffer[offset + i];
            value = (value << 7) | (long)(current & 0x7F);
            if ((current & 0x80) == 0)
                return (value, i + 1);
        }

        if (offset + 8 < buffer.Length)
            value = (value << 8) | buffer[offset + 8];

        return (value, 9);
    }

    private int ReadUInt16BE(int offset)
    {
        if (offset < 0 || offset + 2 > _data.Length) return 0;
        return BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(offset, 2));
    }

    private long ReadUInt32BE(int offset)
    {
        if (offset < 0 || offset + 4 > _data.Length) return 0;
        return BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(offset, 4));
    }

    private static long ReadInt64BE(byte[] buffer, int offset)
    {
        if (offset < 0 || offset + 8 > buffer.Length) return 0;
        return BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(offset, 8));
    }
}
