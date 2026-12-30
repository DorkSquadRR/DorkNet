using Google.Protobuf;

namespace DorkNet.Server.Services.RoomImport;

/// <summary>The format versions in a <c>.room</c> file
/// (<c>docs/recroom-room-files.md</c>, section 2).</summary>
public readonly record struct RoomBlobVersions(int Room, int Circuits, int Objects)
{
    public const int ClientCircuits = 26;
    public const int ClientObjects = 2;

    private const int CircuitsField = 28;
    private const int ObjectsField = 29;
    private const int RoomField = 30;

    /// <summary>Whether this can't be a save: it is empty, cut off or something else.</summary>
    public static bool Damaged(byte[] blob)
    {
        if (blob.Length == 0) return true;
        try { Read(blob); return false; }
        catch (InvalidProtocolBufferException) { return true; }
    }

    public static RoomBlobVersions Read(byte[] blob)
    {
        int room = 0, circuits = 0, objects = 0;
        using var input = new CodedInputStream(blob);
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            switch (WireFormat.GetTagFieldNumber(tag), WireFormat.GetTagWireType(tag))
            {
                case (RoomField, WireFormat.WireType.Varint): room = input.ReadInt32(); break;
                case (CircuitsField, WireFormat.WireType.LengthDelimited): circuits = First(input.ReadBytes()); break;
                case (ObjectsField, WireFormat.WireType.LengthDelimited): objects = First(input.ReadBytes()); break;
                default: input.SkipLastField(); break;
            }
        }
        return new RoomBlobVersions(room, circuits, objects);
    }

    // Both messages keep their version in field 1.
    private static int First(ByteString message)
    {
        using var input = message.CreateCodedInput();
        uint tag;
        while ((tag = input.ReadTag()) != 0)
        {
            if (WireFormat.GetTagFieldNumber(tag) == 1 && WireFormat.GetTagWireType(tag) == WireFormat.WireType.Varint)
                return input.ReadInt32();
            input.SkipLastField();
        }
        return 0;
    }
}
