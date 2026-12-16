using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

//TODO rename project to EventLog?
namespace evtx;

public class EventLog
{
    [Flags]
    public enum EventLogFlag
    {
        None = 0x0,
        IsDirty = 0x1,
        IsFull = 0x2
    }

    private const long EventSignature = 0x00656c6946666c45;
    private const long ChunkSignature = 0x006B6E6843666C45; //ElfChnk\0

    public static long LastSeenTicks;

    /// <summary>
    ///     The number of seconds to use when comparing timestamps. Only event records greater than this value from the
    ///     previous record will be reported as a timestamp anomaly.
    /// </summary>
    public static int TimeDiscrepancyThreshold = 1;

    private readonly Stream _stream;

    public Dictionary<long, int> EventIdMetrics;

    public EventLog(Stream fileStream)
    {
        _stream = fileStream;

        var headerBytes = new byte[HeaderBlockSize];
        var read = ReadFully(fileStream, headerBytes);

        if (read < 0x80 || BitConverter.ToInt64(headerBytes, 0) != EventSignature)
        {
            throw new EventLogParseException("Invalid signature! Expected 'ElfFile'", 0, "FileHeader");
        }

        FirstChunkNumber = BitConverter.ToInt64(headerBytes, 0x8);
        LastChunkNumber = BitConverter.ToInt64(headerBytes, 0x10);

        NextRecordId = BitConverter.ToInt64(headerBytes, 0x18);
        HeaderSize = BitConverter.ToInt32(headerBytes, 0x20);

        MinorVersion = BitConverter.ToInt16(headerBytes, 0x24);
        MajorVersion = BitConverter.ToInt16(headerBytes, 0x26);

        HeaderBlockLength = BitConverter.ToUInt16(headerBytes, 0x28);
        ChunkCount = BitConverter.ToUInt16(headerBytes, 0x2A);

        Flags = (EventLogFlag) BitConverter.ToInt32(headerBytes, 0x78);

        //the CRC covers the first 0x78 bytes
        Crc = BitConverter.ToInt32(headerBytes, 0x7C);
        CalculatedCrc = (int) Crc32.Compute(headerBytes, 0, 0x78);

        ErrorRecords = new Dictionary<long, string>();
    }

    private const int HeaderBlockSize = 0x1000;

    private static int ReadFully(Stream stream, byte[] buffer)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return read;
    }

    /// <summary>0x80</summary>
    public int HeaderSize { get; }

    /// <summary>0x1000: the header block chunks start after</summary>
    public ushort HeaderBlockLength { get; }

    public DateTimeOffset? EarliestTimestamp { get; private set; }
    public DateTimeOffset? LatestTimestamp { get; private set; }


    public int TotalEventLogs { get; private set; }

    public long NextRecordId { get; }

    public long FirstChunkNumber { get; }
    public long LastChunkNumber { get; }

    public ushort ChunkCount { get; }

    public int Crc { get; }
    public int CalculatedCrc { get; }

    public EventLogFlag Flags { get; }

    public short MinorVersion { get; }
    public short MajorVersion { get; }

    public Dictionary<long, string> ErrorRecords { get; }

    public override string ToString()
    {
        var sb = new StringBuilder();

        //sb.AppendLine($"Version: {MajorVersion}.{MinorVersion}");
        sb.AppendLine($"Flags: {Flags}");
        sb.AppendLine($"Chunk count: {ChunkCount}");
        //sb.AppendLine($"First/last Chunk #: {FirstChunkNumber}/{LastChunkNumber}");
        sb.AppendLine($"Stored/Calculated CRC: {Crc:X}/{CalculatedCrc:X}");
        sb.AppendLine($"Earliest timestamp: {EarliestTimestamp?.ToUniversalTime():yyyy-MM-dd HH:mm:ss.fffffff}");
        sb.AppendLine($"Latest timestamp:   {LatestTimestamp?.ToUniversalTime():yyyy-MM-dd HH:mm:ss.fffffff}");
        //sb.AppendLine($"Calculated CRC: {CalculatedCrc:X}");
        sb.AppendLine($"Total event log records found: {TotalEventLogs:N0}");

        return sb.ToString();
    }

    /// <summary>
    ///     Every record in every chunk, in file order. Chunks are independent (each has its own strings and templates),
    ///     so they are parsed in parallel, a batch at a time
    /// </summary>
    public IEnumerable<EventRecord> GetEventRecords()
    {
        EventIdMetrics = new Dictionary<long, int>();
        RecoveredCount = RecoveredDuplicatesOfLive = RecoveredDuplicates = RecoveryFailures = 0;

        //--rr: recovered records come after the live ones, so copies of live records can be dropped
        var live = RecoverRecords ? new HashSet<(ulong, int)>() : null;
        var recovered = RecoverRecords ? new List<EventRecord>() : null;

        var ticksForTimeDelta = 10000000L * TimeDiscrepancyThreshold; //10000000 == ticks in a second
        var batchSize = Math.Max(2, Environment.ProcessorCount * 2);
        var chunkNumber = 0;
        var chunkOffset = _stream.Position;
        var done = false;

        while (done == false)
        {
            var buffers = new List<(byte[] Bytes, long Offset, int Number)>(batchSize);
            while (buffers.Count < batchSize)
            {
                var chunkBuffer = new byte[ChunkInfo.ChunkSize];
                var bytesRead = ReadFully(_stream, chunkBuffer);
                if (bytesRead == 0)
                {
                    done = true;
                    break;
                }

                buffers.Add((chunkBuffer, chunkOffset, chunkNumber));
                chunkOffset += bytesRead;
                chunkNumber += 1;

                if (bytesRead < chunkBuffer.Length)
                {
                    //a truncated file: the rest of the last chunk is zeros
                    done = true;
                    break;
                }
            }

            var chunks = new ChunkInfo[buffers.Count];
            Parallel.For(0, buffers.Count, i =>
            {
                var (bytes, offset, number) = buffers[i];
                if (BitConverter.ToInt64(bytes, 0) != ChunkSignature)
                {
                    Log.Verbose("Skipping chunk at 0x{ChunkOffset:X} as it does not have correct signature", offset);
                    return;
                }

                Log.Debug("Processing chunk at offset 0x{ChunkOffset:X}", offset);
                try
                {
                    chunks[i] = new ChunkInfo(bytes, offset, number, PreparePayloadJson, PrepareXml, RecoverRecords);
                }
                catch (Exception e)
                {
                    Log.Error("Chunk at 0x{ChunkOffset:X} could not be read: {Message}", offset, e.Message);
                }
            });

            foreach (var ci in chunks)
            {
                if (ci == null)
                {
                    continue;
                }

                foreach (var er in ci.EventRecords)
                {
                    if (EarliestTimestamp == null || er.Timestamp.Ticks < EarliestTimestamp.Value.Ticks)
                    {
                        EarliestTimestamp = er.Timestamp;
                    }

                    if (LatestTimestamp == null || er.Timestamp.Ticks > LatestTimestamp.Value.Ticks)
                    {
                        LatestTimestamp = er.Timestamp;
                    }

                    EventIdMetrics.TryGetValue(er.EventId, out var count);
                    EventIdMetrics[er.EventId] = count + 1;

                    //ticksForTimeDelta == totalticks for discrepancy value
                    if (LastSeenTicks > 0 && LastSeenTicks - ticksForTimeDelta > er.TimeCreated.Ticks)
                    {
                        Log.Warning("Record #: {RecordNumber} (timestamp: {TimeCreated:yyyy-MM-dd HH:mm:ss.fffffff}): Warning! Time just went backwards! Last seen time before change: {Ts:yyyy-MM-dd HH:mm:ss.fffffff}", er.RecordNumber, er.TimeCreated, new DateTimeOffset(LastSeenTicks, TimeSpan.Zero).ToUniversalTime());
                    }

                    LastSeenTicks = er.TimeCreated.Ticks;

                    live?.Add(ContentKey(er));

                    yield return er;
                }

                if (recovered != null)
                {
                    recovered.AddRange(ci.RecoveredRecords);
                    RecoveryFailures += ci.RecoveryFailures;
                }

                foreach (var chunkInfoErrorRecord in ci.ErrorRecords)
                {
                    ErrorRecords[chunkInfoErrorRecord.Key] = chunkInfoErrorRecord.Value;
                }

                TotalEventLogs += ci.EventRecords.Count;
                ChunksProcessed += 1;
            }
        }

        if (recovered == null)
        {
            yield break;
        }

        var seen = new HashSet<(ulong, int)>();
        foreach (var er in recovered)
        {
            var key = ContentKey(er);
            if (live.Contains(key))
            {
                //the same record (number, time and content) as a live one: a copy, nothing new
                RecoveredDuplicatesOfLive += 1;
                continue;
            }

            if (seen.Add(key) == false)
            {
                RecoveredDuplicates += 1;
                continue;
            }

            RecoveredCount += 1;
            EventIdMetrics.TryGetValue(er.EventId, out var count);
            EventIdMetrics[er.EventId] = count + 1;
            yield return er;
        }
    }

    /// <summary>
    ///     Also return the records found in chunk slack and in cleared chunks (<see cref="ChunkInfo.RecoveredRecords" />,
    ///     Issues #268), after the live records, marked with <see cref="EventRecord.Recovered" />. Recovered records that
    ///     are the same as a live record, or as another recovered record, are left out (and counted)
    /// </summary>
    public bool RecoverRecords { get; set; }

    /// <summary>Recovered records returned (--rr)</summary>
    public int RecoveredCount { get; private set; }

    /// <summary>Recovered records left out because a live record is the same (record number, time and content)</summary>
    public int RecoveredDuplicatesOfLive { get; private set; }

    /// <summary>Recovered records left out because another recovered record is the same</summary>
    public int RecoveredDuplicates { get; private set; }

    /// <summary>Candidates in slack (signature and size copy) that could not be read as records</summary>
    public int RecoveryFailures { get; private set; }

    /// <summary>Set while the chunks are parsed in parallel (--rr)</summary>
    private static (ulong, int) ContentKey(EventRecord er) => er.ContentKey ?? er.ComputeContentKey();

    /// <summary>
    ///     Build each record's <see cref="EventRecord.PayloadAsJson" /> while its chunk is parsed (in parallel) instead
    ///     of when it is asked for
    /// </summary>
    public bool PreparePayloadJson { get; set; }

    /// <summary>Write each record's <see cref="EventRecord.ConvertPayloadToXml" /> while its chunk is parsed</summary>
    public bool PrepareXml { get; set; }

    /// <summary>Chunks that had a chunk signature</summary>
    public int ChunksProcessed { get; private set; }
}
