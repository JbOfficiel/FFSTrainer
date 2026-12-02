using System.Text;

namespace FFSTrainer.Game;

/// <summary>
/// Reads the engine's object table (Unreal Engine 5.8 layout). The two global addresses are found by
/// searching the game's data section for their structure, and checked before use.
/// </summary>
public sealed class UnrealWorld
{
    const int ItemSize = 24, ItemObject = 8, ChunkCount = 0x10000;
    const int ObjClass = 0x10, ObjName = 0x18, ObjOuter = 0x20;
    const int StructSuper = 0x40, StructFields = 0x50, StructScript = 0x60;
    const int FieldNext = 0x18, FieldName = 0x20, PropertyOffset = 0x44;

    public readonly record struct Entry(ulong Address, ulong Class, uint Name, uint Number, ulong Outer);

    readonly GameProcess game;
    readonly ulong namePool, objectTable;
    readonly Dictionary<uint, string> names = [];

    public UnrealWorld(GameProcess game)
    {
        this.game = game;
        var data = FindDataSection();
        namePool = FindNamePool(data.Address, data.Bytes);
        objectTable = FindObjectTable(data.Address, data.Bytes);
    }

    (ulong Address, byte[] Bytes) FindDataSection()
    {
        var pe = game.Base + game.U32(game.Base + 0x3C);
        var header = game.Read(pe, 24) ?? throw new InvalidOperationException("En-tête du jeu illisible.");
        var sections = pe + 24 + BitConverter.ToUInt16(header, 20);
        for (var i = 0; i < BitConverter.ToUInt16(header, 6); i++)
        {
            var section = game.Read(sections + (ulong)(i * 40), 40)!;
            if (Encoding.ASCII.GetString(section, 0, 8).TrimEnd('\0') != ".data") continue;
            var address = game.Base + BitConverter.ToUInt32(section, 12);
            return (address, game.Read(address, BitConverter.ToInt32(section, 8)) ?? throw new InvalidOperationException("Section .data illisible."));
        }
        throw new InvalidOperationException("Section .data introuvable.");
    }

    ulong FindNamePool(ulong address, byte[] data)
    {
        for (var i = 0; i + 8 <= data.Length; i += 8)
        {
            var block = BitConverter.ToUInt64(data, i);
            if (block is < 0x10000 or > 0x7FFF_FFFF_0000 || (block & 0xFFFF) != 0) continue;
            var start = game.Read(block, 20);
            if (start != null && Encoding.ASCII.GetString(start, 2, 4) == "None" && Encoding.ASCII.GetString(start, 8, 12) == "ByteProperty")
                return address + (ulong)i;
        }
        throw new InvalidOperationException("Table des noms introuvable.");
    }

    ulong FindObjectTable(ulong address, byte[] data)
    {
        for (var i = 0; i + 24 <= data.Length; i += 8)
        {
            var chunks = BitConverter.ToUInt64(data, i);
            if (chunks is < 0x10000 or > 0x7FFF_FFFF_0000) continue;
            int count = BitConverter.ToInt32(data, i + 8), max = BitConverter.ToInt32(data, i + 12);
            int chunkNum = BitConverter.ToInt32(data, i + 16), chunkMax = BitConverter.ToInt32(data, i + 20);
            if (count < 10000 || max < count || max % ChunkCount != 0 || chunkMax != max / ChunkCount) continue;
            if (chunkNum != (count + ChunkCount - 1) / ChunkCount) continue;
            var first = game.U64(game.U64(chunks) + ItemObject);
            if (first != 0 && FullName(first) == "/Script/CoreUObject") return address + (ulong)i;
        }
        throw new InvalidOperationException("Table des objets introuvable.");
    }

    public string Name(uint index)
    {
        if (names.TryGetValue(index, out var cached)) return cached;
        var entry = game.U64(namePool + (index >> 16) * 8) + (index & 0xFFFF) * 2;
        if (game.Read(entry, 2) is not { } raw) return "";
        var header = BitConverter.ToUInt16(raw);
        var wide = (header & 1) != 0;
        var length = header >> 6;
        if (game.Read(entry + 2, wide ? length * 2 : length) is not { } text) return "";
        return names[index] = (wide ? Encoding.Unicode : Encoding.Latin1).GetString(text);
    }

    public Entry? Describe(ulong address) => game.Read(address, 0x28) is not { } b ? null : new Entry(
        address, BitConverter.ToUInt64(b, ObjClass), BitConverter.ToUInt32(b, ObjName),
        BitConverter.ToUInt32(b, ObjName + 4), BitConverter.ToUInt64(b, ObjOuter));

    public string ObjectName(ulong address) => Describe(address) is { } e ? Name(e.Name) : "";

    public string FullName(ulong address)
    {
        var parts = new List<string>();
        while (address != 0 && parts.Count < 8 && Describe(address) is { } e)
        {
            parts.Insert(0, Name(e.Name));
            address = e.Outer;
        }
        return string.Join('.', parts);
    }

    public IEnumerable<Entry> Objects()
    {
        var chunks = game.U64(objectTable);
        var count = (int)game.U32(objectTable + 8);
        for (var start = 0; start < count; start += ChunkCount)
        {
            var n = Math.Min(ChunkCount, count - start);
            if (game.Read(game.U64(chunks + (ulong)(start / ChunkCount * 8)), n * ItemSize) is not { } items) continue;
            for (var i = 0; i < n; i++)
            {
                var address = BitConverter.ToUInt64(items, i * ItemSize + ItemObject);
                if (address != 0 && Describe(address) is { } e) yield return e;
            }
        }
    }

    public (ulong Address, int Length) Script(ulong function) =>
        (game.U64(function + StructScript), (int)game.U32(function + StructScript + 8));

    public ulong Super(ulong type) => game.U64(type + StructSuper);

    /// <summary>Finds a property declared by a class or one of its parents.</summary>
    public (ulong Address, int Offset) Property(ulong type, string name)
    {
        for (; type != 0; type = Super(type))
            for (var field = game.U64(type + StructFields); field != 0; field = game.U64(field + FieldNext))
                if (Name(game.U32(field + FieldName)).Equals(name, StringComparison.OrdinalIgnoreCase))
                    return (field, (int)game.U32(field + PropertyOffset));
        throw new InvalidOperationException($"Propriété {name} introuvable.");
    }
}
