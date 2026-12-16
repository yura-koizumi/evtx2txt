using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using evtx.BinXml;

namespace evtx;

public class EventRecord
{
    private const int RecordHeaderSize = 0x18;


    private string _xml;
    private string _payloadJson;
    private string _payloadXml;
    private bool _payloadSet;
    private OutElement _payload;
    private OutElement _root;

    internal EventRecord(ChunkInfo chunk, BinXmlParser parser, Renderer renderer, int position, int size)
    {
        var b = chunk.ChunkBytes;
        if (size < RecordHeaderSize + 4 || position + size > b.Length)
        {
            throw new EventLogParseException($"Record size 0x{size:X} does not fit in the chunk", position, "EventRecord");
        }

        RecordPosition = position;
        ChunkNumber = chunk.ChunkNumber;
        Size = (uint)size;
        RecordNumber = BitConverter.ToInt64(b, position + 8);

        var timestamp = ValueFormatter.FileTimeValue(BitConverter.ToInt64(b, position + 16));
        Timestamp = timestamp ?? throw new EventLogParseException("Record timestamp is not a valid FILETIME", position + 16, "EventRecord");


        var end = position + size - 4;
        var nodes = parser.ParseFragment(position + RecordHeaderSize, end, false, 0, out var stop);
        FindHiddenRecord(b, stop, end);

        var output = new List<object>();
        renderer.RenderRecord(nodes, output);

        var root = output.OfType<OutElement>().FirstOrDefault();
        if (root == null)
        {
            throw new EventLogParseException("Record does not contain an event", position, "EventRecord");
        }

        //the XML is written when it is asked for
        _root = root;
        BuildProperties(root);
    }

    public string UserName { get; private set; }
    public string RemoteHost { get; private set; }
    public string ExecutableInfo { get; private set; }

    public int ChunkNumber { get; }

    public string Computer { get; private set; }

    /// <summary>The EventData or UserData element (or the element after System when there is neither), as XML</summary>
    public string Payload
    {
        get
        {
            if (_payloadSet == false)
            {
                //line breaks as LF, as the XmlReader that used to extract it gave them
                var xml = ConvertPayloadToXml();
                _payloadXml = _payload == null ? string.Empty : xml.Substring(_payload.XmlStart, _payload.XmlEnd - _payload.XmlStart).Replace("\r\n", "\n");
                _payloadSet = true;
            }

            return _payloadXml;
        }
        set
        {
            _payloadXml = value;
            _payloadSet = true;
        }
    }

    public string UserId { get; private set; }
    public string Channel { get; private set; }
    public string Provider { get; private set; }
    public int EventId { get; private set; }
    public string EventRecordId { get; private set; }
    public int ProcessId { get; private set; }
    public int ThreadId { get; private set; }
    public string Level { get; private set; }
    public string Keywords { get; private set; }
    public string SourceFile { get; set; }

    /// <summary>Where a hidden record starts in this record's slack (0 for none)</summary>
    public long ExtraDataOffset { get; set; }

    public bool HiddenRecord { get; set; }

    /// <summary>
    ///     Null for a live record; for one recovered with --rr, where it was found: <see cref="ChunkInfo.RecoveredFromSlack" />,
    ///     <see cref="ChunkInfo.RecoveredFromClearedChunk" /> or <see cref="ChunkInfo.RecoveredAfterError" />
    /// </summary>
    public string Recovered { get; internal set; }

    /// <summary>--rr: <see cref="ComputeContentKey" />, computed while the chunk is parsed</summary>
    internal (ulong, int)? ContentKey { get; set; }

    /// <summary>
    ///     FNV-1a hash and length of what tells two records apart: the record number, time, EventRecordID, event id,
    ///     provider, channel, computer and the payload (as JSON, which the CSV and JSON outputs build anyway)
    /// </summary>
    internal (ulong, int) ComputeContentKey()
    {
        var text = string.Join("\u0001", RecordNumber.ToString(CultureInfo.InvariantCulture), Timestamp.UtcTicks.ToString(CultureInfo.InvariantCulture),
            EventRecordId, EventId.ToString(CultureInfo.InvariantCulture), Provider, Channel, Computer, PayloadAsJson());
        var hash = 14695981039346656037UL;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        ContentKey = (hash, text.Length);
        return ContentKey.Value;
    }

    /// <summary>
    ///     This should match the Timestamp pulled from the data, but this one is explicitly from the XML via the substitution
    ///     values
    /// </summary>
    public DateTimeOffset TimeCreated { get; private set; }

    [IgnoreDataMember] public int RecordPosition { get; }

    [IgnoreDataMember] public uint Size { get; }

    public long RecordNumber { get; }

    [IgnoreDataMember] public DateTimeOffset Timestamp { get; }

    /// <summary>
    ///     <see cref="Payload" /> as JSON (empty when there is none), written straight from the event: the same text
    ///     Json.NET's SerializeXmlNode gives for the payload XML
    /// </summary>
    public string PayloadAsJson()
    {
        return _payloadJson ??= _payload == null ? string.Empty : JsonOutput.Write(_payload, false);
    }

    /// <summary>The whole event as JSON (what Json.NET's SerializeXmlNode gives for <see cref="ConvertPayloadToXml" />)</summary>
    public string EventAsJson()
    {
        return JsonOutput.Write(_root, true);
    }

    /// <summary>The event as XML</summary>
    public string ConvertPayloadToXml()
    {
        if (_xml == null)
        {
            var sb = new StringBuilder((int)Size * 3);
            new XmlTextOutput(sb).Write(_root);
            _xml = sb.ToString();
        }

        return _xml;
    }

    /// <summary>
    ///     A record signature ("**") in the slack right after the event data: data left from another record, or a
    ///     record hidden there (e.g. by DanderSpritz's eventlogedit, which grows a record over the one it deletes)
    /// </summary>
    private void FindHiddenRecord(byte[] b, int start, int end)
    {
        //the first 0x2A within 16 bytes of the end of the event data, followed by another
        var last = Math.Min(start + 16, end - 1);
        for (var i = start; i < last; i++)
        {
            if (b[i] != 0x2A)
            {
                continue;
            }

            if (b[i + 1] == 0x2A)
            {
                ExtraDataOffset = i - RecordPosition;
            }

            return;
        }
    }

    /// <summary>A whole record at <see cref="ExtraDataOffset" /> (signature, size, size copy) that is not this one</summary>
    internal bool HasHiddenRecord(byte[] b)
    {
        if (ExtraDataOffset <= 0)
        {
            return false;
        }

        var i = RecordPosition + (int)ExtraDataOffset;
        var end = RecordPosition + (int)Size;
        if (i + RecordHeaderSize + 4 > end || BitConverter.ToUInt32(b, i) != 0x00002A2A)
        {
            return false;
        }

        var size = BitConverter.ToInt32(b, i + 4);
        return size >= RecordHeaderSize + 4 && i + (long)size <= end && BitConverter.ToInt64(b, i + 8) != RecordNumber;
    }

    private void BuildProperties(OutElement root)
    {
        var system = root.Child("System");
        if (system != null)
        {
            foreach (var c in system.Children)
            {
                if (c is not OutElement e)
                {
                    continue;
                }

                switch (e.Name)
                {
                    case "Provider":
                        Provider = e.Attribute("Name");
                        break;
                    case "EventID":
                        EventId = int.TryParse(e.Text().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0;
                        break;
                    case "Level":
                        Level = LevelName(e.Text().Trim());
                        break;
                    case "Keywords":
                        Keywords = KeywordsName(e.Text());
                        break;
                    case "TimeCreated":
                        var st = e.Attribute("SystemTime");
                        if (st != null && DateTimeOffset.TryParse(st, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var tc))
                        {
                            TimeCreated = tc.ToUniversalTime();
                        }

                        break;
                    case "EventRecordID":
                        EventRecordId = e.Text();
                        break;
                    case "Execution":
                        if (int.TryParse(e.Attribute("ProcessID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
                        {
                            ProcessId = pid;
                        }

                        if (int.TryParse(e.Attribute("ThreadID"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tid))
                        {
                            ThreadId = tid;
                        }

                        break;
                    case "Channel":
                        Channel = e.Text();
                        break;
                    case "Computer":
                        Computer = e.Text();
                        break;
                    case "Security":
                        UserId = e.Attribute("UserID");
                        break;
                }
            }
        }

        OutElement payload = null;
        var afterSystem = false;
        OutElement firstAfterSystem = null;
        foreach (var c in root.Children)
        {
            if (c is not OutElement e)
            {
                continue;
            }

            if (e.Name == "EventData" || e.Name == "UserData")
            {
                payload = e;
            }

            if (afterSystem && firstAfterSystem == null)
            {
                firstAfterSystem = e;
            }

            if (e == system)
            {
                afterSystem = true;
            }
        }

        payload ??= firstAfterSystem;
        _payload = payload;

    }

    private static string LevelName(string level)
    {
        switch (level)
        {
            case "0":
                return "LogAlways";
            case "1":
                return "Critical";
            case "2":
                return "Error";
            case "3":
                return "Warning";
            case "4":
                return "Info";
            case "5":
                return "Verbose";
            case "8":
                return "Success";
            case "16":
                return "Failure";
            default:
                return level;
        }
    }

    private static string KeywordsName(string kw)
    {
        switch (kw)
        {
            case "0x8010000000000000":
                return "Audit failure";
            case "0x8020000000000000":
                return "Audit success";
            case "0x8000000000000010":
                return "Time";
            case "0x8000000000000080":
                return "State";
            case "0x8000000000000040":
                return "Reboot";
            case "0x8000000000000018":
                return "Installation";
            case "0x8000000000000014":
                return "Download";
            case "0x8080000000000000":
                return "Audit success, classic";
            case "0x8000000000000000":
                return "Classic";
            default:
                return kw;
        }
    }

    public override string ToString()
    {
        return
            $"Record position: 0x{RecordPosition:X4} Record #: {RecordNumber.ToString().PadRight(3)} Timestamp: {Timestamp:yyyy-MM-dd HH:mm:ss.fffffff} Event ID: {EventId}";
    }
}

