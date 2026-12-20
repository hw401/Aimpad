using System.Text.Json;

namespace Aimpad.Scanning;

// Both endpoints ship together. Rare messages retain the JSON schema. High-volume
// records are self-delimiting. The next operation is flushed BEFORE entering UIA.
public static class HostFrames
{
    private enum Kind : byte { Json, Pending, Done, Read, Scan }
    private static readonly string[] Phases = ["FromHandle", "GetRuntimeId", "GetUpdatedCache", "GetFirstChild", "GetNextSibling"];

    public static void Write(BinaryWriter writer, UiaMessage message)
    {
        if (message.Node is { Failed: false } node && Array.IndexOf(Phases, node.Phase) is >= 0 and var phase)
        {
            var kind = node.Pending ? Kind.Pending : node.ReadCompleted ? Kind.Read : Kind.Done;
            writer.Write((byte)kind);
            writer.Write7BitEncodedInt64(message.Id);
            if (kind == Kind.Done) return;
            writer.Write7BitEncodedInt64(message.Handle);
            writer.Write7BitEncodedInt64(message.Cycle);
            writer.Write((byte)phase);
            writer.Write7BitEncodedInt(node.Attempt);
            writer.Write(node.Key);
            if (kind == Kind.Read)
            {
                var read = node.Read!;
                writer.Write((byte)read.Rejection);
                writer.Write(read.UnknownType);
                writer.Write(read.IsContainer);
                WriteId(writer, read.RuntimeId);
                writer.Write(read.Target != null);
                if (read.Target is { } target)
                {
                    WriteTarget(writer, target);
                    WritePath(writer, read.Ancestors!);
                }
                return;
            }
        }
        else if (message.Scan is { Entries: { } entries } scan)
        {
            writer.Write((byte)Kind.Scan);
            writer.Write((message with { Scan = scan with { Entries = null } }).Serialize());
            writer.Write7BitEncodedInt(entries.Length);
            foreach (var entry in entries)
            {
                WriteTarget(writer, entry.Target);
                WriteId(writer, entry.RuntimeId);
                WritePath(writer, entry.Ancestors);
                writer.Write(entry.IsContainer);
            }
        }
        else
        {
            writer.Write((byte)Kind.Json);
            writer.Write(message.Serialize());
        }
        writer.Flush();
    }

    public static UiaMessage Read(BinaryReader reader)
    {
        var kind = (Kind)reader.ReadByte();
        if (kind is Kind.Json or Kind.Scan)
        {
            var message = JsonSerializer.Deserialize<UiaMessage>(reader.ReadString()) ?? throw new InvalidDataException();
            if (kind == Kind.Json) return message;
            var scan = message.Scan ?? throw new InvalidDataException();
            var entries = new WireCachedTarget[Count(reader)];
            for (var i = 0; i < entries.Length; i++)
                entries[i] = new(ReadTarget(reader), ReadId(reader), ReadPath(reader), reader.ReadBoolean());
            return message with { Scan = scan with { Entries = entries } };
        }
        var id = reader.Read7BitEncodedInt64();
        if (kind == Kind.Done) return new("progress", id);
        if (kind is not (Kind.Read or Kind.Pending)) throw new InvalidDataException();
        var handle = reader.Read7BitEncodedInt64();
        var cycle = reader.Read7BitEncodedInt64();
        var index = reader.ReadByte();
        if (index >= Phases.Length) throw new InvalidDataException();
        var phase = Phases[index];
        var attempt = reader.Read7BitEncodedInt();
        var key = reader.ReadString();
        NodeReadResult? read = null;
        if (kind == Kind.Read)
        {
            var rejection = (NodeRejection)reader.ReadByte();
            var unknown = reader.ReadBoolean();
            var container = reader.ReadBoolean();
            var runtimeId = ReadId(reader);
            var target = reader.ReadBoolean() ? ReadTarget(reader) : null;
            read = new(target, rejection, unknown, runtimeId, target == null ? null : ReadPath(reader), container);
        }
        return new("progress", id, handle, Phase: phase, Cycle: cycle,
            Node: new(key, phase, attempt, kind == Kind.Pending, ReadCompleted: read != null, Read: read));
    }

    private static int Count(BinaryReader reader) => reader.Read7BitEncodedInt() is >= 0 and <= 4_000_000 and var n
        ? n : throw new InvalidDataException();

    private static void WriteId(BinaryWriter writer, string? id)
    {
        writer.Write(id != null);
        if (id != null) writer.Write(id);
    }

    private static string? ReadId(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    private static void WriteTarget(BinaryWriter writer, WireTarget target)
    {
        writer.Write(target.Id);
        writer.Write(target.Name);
        writer.Write(target.X);
        writer.Write(target.Y);
        writer.Write(target.Width);
        writer.Write(target.Height);
        writer.Write7BitEncodedInt64(target.Window);
        writer.Write7BitEncodedInt(target.SliderHeaderHeight);
    }

    private static WireTarget ReadTarget(BinaryReader reader) => new(reader.ReadString(), reader.ReadString(),
        reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt());

    private static void WritePath(BinaryWriter writer, string[] path)
    {
        writer.Write7BitEncodedInt(path.Length);
        foreach (var id in path) writer.Write(id);
    }

    private static string[] ReadPath(BinaryReader reader)
    {
        var path = new string[Count(reader)];
        for (var i = 0; i < path.Length; i++) path[i] = reader.ReadString();
        return path;
    }
}
