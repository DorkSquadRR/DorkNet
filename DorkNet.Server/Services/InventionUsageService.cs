using DorkNet.Server.Data;
using DorkNet.Server.Data.Entities;
using Google.Protobuf;
using Microsoft.EntityFrameworkCore;

namespace DorkNet.Server.Services;

/// <summary>Records which inventions a room save contains. The client packs them
/// as a base64 protobuf: a format version and a map of invention id to number of
/// copies (NLDBPDCNNCF.FLIFOGECLKO builds it for
/// <c>rooms/{id}/subrooms/{id}/data</c>).</summary>
public class InventionUsageService(DorkNetDbContext db)
{
    /// <summary>Stages the rows; the caller saves. An invention's
    /// NumPlayersHaveUsedInRoom goes up the first time a player other than its
    /// creator saves it into a room.</summary>
    public async Task RecordAsync(long roomId, long playerId, string? encoded)
    {
        var used = Decode(encoded);
        if (used.Count == 0) return;
        var ids = used.Keys.ToList();
        var inventions = await db.Inventions.Where(i => ids.Contains(i.Id) && !i.IsDeleted).ToListAsync();
        var mine = await db.InventionUsages
            .Where(u => u.PlayerId == playerId && ids.Contains(u.InventionId))
            .ToListAsync();
        foreach (var invention in inventions)
        {
            if (invention.CreatorPlayerId != playerId && mine.All(u => u.InventionId != invention.Id))
                invention.NumPlayersHaveUsedInRoom += 1;
            var row = mine.FirstOrDefault(u => u.InventionId == invention.Id && u.RoomId == roomId);
            if (row is null)
                db.InventionUsages.Add(row = new InventionUsageEntity
                {
                    InventionId = invention.Id, RoomId = roomId, PlayerId = playerId,
                });
            row.Count = used[invention.Id];
            row.UpdatedAt = DateTime.UtcNow;
        }
    }

    /// <summary>Reads every length-delimited top-level field as one map entry
    /// (1 = invention id, 2 = count). Anything unreadable counts as no usage: it
    /// must not fail the save it came with.</summary>
    public static Dictionary<long, int> Decode(string? encoded)
    {
        var used = new Dictionary<long, int>();
        if (string.IsNullOrWhiteSpace(encoded)) return used;
        try
        {
            using var input = new CodedInputStream(Convert.FromBase64String(encoded));
            while (input.ReadTag() is var tag and not 0)
            {
                if (WireFormat.GetTagWireType(tag) != WireFormat.WireType.LengthDelimited)
                {
                    input.SkipLastField();
                    continue;
                }
                using var entry = input.ReadBytes().CreateCodedInput();
                long id = 0;
                var count = 0;
                while (entry.ReadTag() is var field and not 0)
                {
                    switch (field)
                    {
                        case 8: id = entry.ReadInt64(); break;
                        case 16: count = entry.ReadInt32(); break;
                        default: entry.SkipLastField(); break;
                    }
                }
                if (id > 0 && count > 0) used[id] = count;
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidProtocolBufferException)
        {
            used.Clear();
        }
        return used;
    }
}
