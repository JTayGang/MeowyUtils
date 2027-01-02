using System.Text;

namespace RealDebuffs.Effects.Framework.Anatomy;

/// A vertex of a model file: where it is in the model's reference pose, and the bone it follows most (with every bone's
/// share, for reshaping it to another race).
public readonly record struct ModelVertex(Vector3 Position, string Bone, (string Bone, float Weight)[] Weights);

/// Reads just what measuring the skin needs from a .mdl (from FPSBooster): the finest level's vertex positions, weights and bone names.
/// Anything that does not add up returns false; nothing is guessed.
public static class ModelFile
{
    /// triangles: filled with three vertices each when given, and then every vertex is read, none thinned out.
    public static bool TryRead(byte[] data, int maxVertices, out List<ModelVertex> vertices, out string error, List<int>? triangles = null)
    {
        vertices = new List<ModelVertex>();
        error = string.Empty;
        try
        {
            using var r = new BinaryReader(new MemoryStream(data, false));
            var s = r.BaseStream;

            uint version = r.ReadUInt32();
            r.ReadUInt32(); r.ReadUInt32();                       // stack and runtime sizes
            int declarations = r.ReadUInt16();
            r.ReadUInt16();                                       // materials
            uint vertexData = r.ReadUInt32();                     // the finest level of detail
            s.Position = 28; uint indexData = r.ReadUInt32();     // its triangles
            s.Position = 68;

            // One declaration per mesh: up to 17 elements of 8 bytes, ended by stream 255.
            var elements = new (byte Stream, byte Offset, byte Type, byte Usage)[declarations][];
            for (int d = 0; d < declarations; d++)
            {
                var list = new List<(byte, byte, byte, byte)>();
                long start = s.Position;
                for (int e = 0; e < 17; e++)
                {
                    byte stream = r.ReadByte();
                    if (stream == 255) break;
                    list.Add((stream, r.ReadByte(), r.ReadByte(), r.ReadByte()));
                    s.Position += 4;                              // usage index and padding
                }
                elements[d] = list.ToArray();
                s.Position = start + 17 * 8;
            }

            r.ReadUInt16(); r.ReadUInt16();                       // string count
            byte[] strings = r.ReadBytes(checked((int)r.ReadUInt32()));

            long model = s.Position;
            r.ReadSingle();                                       // radius
            int meshCount = r.ReadUInt16(), attributes = r.ReadUInt16(), submeshes = r.ReadUInt16(), materials = r.ReadUInt16();
            int boneCount = r.ReadUInt16(), boneTables = r.ReadUInt16();
            s.Position = model + 24;
            int elementIds = r.ReadUInt16(), terrainMeshes = r.ReadByte(), flags = r.ReadByte();
            s.Position = model + 38;
            int terrainSubmeshes = r.ReadUInt16();
            s.Position = model + 56 + elementIds * 32L;

            int firstMesh = r.ReadUInt16(), lodMeshes = r.ReadUInt16();
            s.Position += 56 + 2 * 60;                            // rest of this level and the other two
            if ((flags & 0x10) != 0) s.Position += 3 * 40;        // extra levels

            var meshes = new (int Count, int Table, uint[] Offset, byte[] Stride)[meshCount]; var faces = new (uint Count, uint Start)[meshCount];
            for (int m = 0; m < meshCount; m++)
            {
                int count = r.ReadUInt16();
                s.Position += 2;                                  // padding
                uint corners = r.ReadUInt32();
                s.Position += 2 + 2 + 2;                          // material, submeshes
                int table = r.ReadUInt16();
                faces[m] = (corners, r.ReadUInt32());
                meshes[m] = (count, table, new[] { r.ReadUInt32(), r.ReadUInt32(), r.ReadUInt32() },
                    new[] { r.ReadByte(), r.ReadByte(), r.ReadByte() });
                r.ReadByte();                                     // stream count
            }

            s.Position += attributes * 4L + terrainMeshes * 20L + submeshes * 16L + terrainSubmeshes * 12L + materials * 4L;
            var bones = new string[boneCount];
            for (int b = 0; b < boneCount; b++) bones[b] = StringAt(strings, r.ReadUInt32());

            var tables = new ushort[boneTables][];
            if (version <= 0x01000005)
            {
                for (int t = 0; t < boneTables; t++)
                {
                    var indices = new ushort[64];
                    for (int i = 0; i < 64; i++) indices[i] = r.ReadUInt16();
                    int count = r.ReadByte();
                    s.Position += 3;
                    tables[t] = indices[..Math.Min(count, 64)];
                }
            }
            else
            {
                // Pairs of (offset, count); an offset is counted in 4-byte steps from its own pair.
                long start = s.Position;
                var pairs = new (int Offset, int Count)[boneTables];
                for (int t = 0; t < boneTables; t++) pairs[t] = (r.ReadUInt16(), r.ReadUInt16());
                for (int t = 0; t < boneTables; t++)
                {
                    s.Position = start + t * 4L + pairs[t].Offset * 4L;
                    tables[t] = new ushort[pairs[t].Count];
                    for (int i = 0; i < pairs[t].Count; i++) tables[t][i] = r.ReadUInt16();
                }
            }

            for (int m = firstMesh; m < Math.Min(firstMesh + lodMeshes, meshCount) && m < declarations; m++)
            {
                var mesh = meshes[m];
                if ((uint)mesh.Table >= (uint)tables.Length) continue;
                var table = tables[mesh.Table];
                (byte Stream, byte Offset, byte Type, byte Usage)? position = null, weights = null, indices = null;
                foreach (var e in elements[m])
                {
                    if (e.Usage == 0) position ??= e;
                    else if (e.Usage == 1) weights ??= e;
                    else if (e.Usage == 2) indices ??= e;
                }
                if (position is not { } pe || weights is not { } we || indices is not { } ie || pe.Stream > 2 || we.Stream > 2 || ie.Stream > 2)
                    continue;

                // Thin very dense meshes evenly: the outline survives and the work stays bounded.
                int step = triangles != null ? 1 : Math.Max(1, mesh.Count / 6000);
                if (triangles != null && vertices.Count + mesh.Count > maxVertices) continue;
                int[]? now = triangles != null ? new int[mesh.Count] : null; if (now != null) Array.Fill(now, -1);      // where each vertex of this mesh has gone
                for (int v = 0; v < mesh.Count && vertices.Count < maxVertices; v += step)
                {
                    long At((byte Stream, byte Offset, byte Type, byte Usage) e) => vertexData + mesh.Offset[e.Stream] + (long)v * mesh.Stride[e.Stream] + e.Offset;

                    s.Position = At(pe);
                    Vector3 p;
                    if (pe.Type is 2 or 3) p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    else if (pe.Type is 13 or 14) p = new Vector3((float)r.ReadHalf(), (float)r.ReadHalf(), (float)r.ReadHalf());
                    else break;

                    // Four bones as bytes, or eight in the newer eight-byte form.
                    int influences = we.Type is 16 or 17 ? 8 : 4;
                    s.Position = At(we);
                    byte[] w = r.ReadBytes(influences);
                    s.Position = At(ie);
                    byte[] ix = r.ReadBytes(influences);
                    if (w.Length < influences || ix.Length < influences) break;

                    float total = 0f;
                    for (int i = 0; i < influences; i++) total += w[i];
                    if (total <= 0f) continue;
                    var shares = new List<(string, float)>(4);
                    int most = -1;
                    string name = string.Empty;
                    for (int i = 0; i < influences; i++)
                    {
                        if (w[i] == 0 || ix[i] >= table.Length || table[ix[i]] >= bones.Length) continue;
                        shares.Add((bones[table[ix[i]]], w[i] / total));
                        if (w[i] > most) { most = w[i]; name = bones[table[ix[i]]]; }
                    }
                    if (name.Length > 0 && TentaclePoseMath.IsFinite(p)) { if (now != null) now[v] = vertices.Count; vertices.Add(new ModelVertex(p, name, shares.ToArray())); }
                }
                if (now == null) continue;
                s.Position = indexData + faces[m].Start * 2L;
                for (uint k = 0; k + 2 < faces[m].Count; k += 3)
                {
                    int a = r.ReadUInt16(), b = r.ReadUInt16(), c = r.ReadUInt16();
                    if (a >= now.Length || b >= now.Length || c >= now.Length || a == b || b == c || a == c || now[a] < 0 || now[b] < 0 || now[c] < 0) continue;
                    triangles!.Add(now[a]); triangles.Add(now[b]); triangles.Add(now[c]);
                }
            }

            if (vertices.Count == 0) error = "no weighted vertices";
            return vertices.Count > 0;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            error = "not a model this reader understands (" + ex.GetType().Name + ")";
            vertices.Clear();
            return false;
        }
    }

    static string StringAt(byte[] strings, uint offset)
    {
        if (offset >= strings.Length) return string.Empty;
        int end = (int)offset;
        while (end < strings.Length && strings[end] != 0) end++;
        return Encoding.UTF8.GetString(strings, (int)offset, end - (int)offset);
    }
}

/// The game's per-race reshaping (chara/xls/boneDeformer/human.pbd): a model made for one race is moved bone by bone to fit
/// another's skeleton as it is drawn.
public sealed class RaceDeformer
{
    readonly record struct Entry(ushort Race, int Tree, int Offset);
    readonly Entry[] _entries;
    readonly (int Parent, int Entry)[] _tree;
    readonly byte[] _data;

    RaceDeformer(byte[] data, Entry[] entries, (int, int)[] tree) { _data = data; _entries = entries; _tree = tree; }

    public static RaceDeformer? TryRead(byte[] data)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(data, false));
            int count = r.ReadInt32();
            if (count <= 0 || count > 512) return null;
            var entries = new Entry[count];
            for (int i = 0; i < count; i++)
            {
                ushort race = r.ReadUInt16();
                int tree = r.ReadInt16();
                int offset = r.ReadInt32();
                r.ReadSingle();
                entries[i] = new Entry(race, tree, offset);
            }
            var nodes = new (int, int)[count];
            for (int i = 0; i < count; i++)
            {
                int parent = r.ReadInt16();
                r.ReadInt16(); r.ReadInt16();
                nodes[i] = (parent, r.ReadInt16());
            }
            return new RaceDeformer(data, entries, nodes);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { return null; }
    }

    int IndexOf(ushort race) => Array.FindIndex(_entries, e => e.Race == race);

    int ParentOf(int entry)
    {
        int node = _entries[entry].Tree;
        if ((uint)node >= (uint)_tree.Length) return -1;
        int parent = _tree[node].Parent;
        return (uint)parent < (uint)_tree.Length ? _tree[parent].Entry : -1;
    }

    /// Rows of a 3x4 transform per bone.
    Dictionary<string, (Vector4 X, Vector4 Y, Vector4 Z)> Matrices(int entry)
    {
        var result = new Dictionary<string, (Vector4, Vector4, Vector4)>();
        int start = _entries[entry].Offset;
        if (start <= 0 || start + 4 > _data.Length) return result;
        int count = BitConverter.ToInt32(_data, start);
        if (count <= 0 || count > 2048) return result;
        int names = start + 4, at = names + count * 2 + (count & 1) * 2;
        if (at + count * 48 > _data.Length) return result;
        for (int i = 0; i < count; i++)
        {
            int name = start + BitConverter.ToUInt16(_data, names + i * 2), end = name;
            while (end < _data.Length && _data[end] != 0) end++;
            Vector4 Row(int k) => new(BitConverter.ToSingle(_data, at + i * 48 + k * 16), BitConverter.ToSingle(_data, at + i * 48 + k * 16 + 4),
                BitConverter.ToSingle(_data, at + i * 48 + k * 16 + 8), BitConverter.ToSingle(_data, at + i * 48 + k * 16 + 12));
            result[Encoding.ASCII.GetString(_data, name, end - name)] = (Row(0), Row(1), Row(2));
        }
        return result;
    }

    /// Moves vertices made for modelRace onto skeletonRace's proportions. False when the file does not link the two.
    public bool TryReshape(List<ModelVertex> vertices, ushort modelRace, ushort skeletonRace)
    {
        if (modelRace == skeletonRace) return true;
        int from = IndexOf(skeletonRace);
        if (from < 0 || IndexOf(modelRace) < 0) return false;

        // The steps from the wearer's race down to (not including) the model's race, applied model side first.
        var chain = new List<Dictionary<string, (Vector4 X, Vector4 Y, Vector4 Z)>>();
        int entry = from, guard = 0;
        while (entry >= 0 && _entries[entry].Race != modelRace && guard++ < 32)
        {
            chain.Add(Matrices(entry));
            entry = ParentOf(entry);
        }
        if (entry < 0) return false;

        for (int v = 0; v < vertices.Count; v++)
        {
            Vector3 position = vertices[v].Position;
            for (int c = chain.Count - 1; c >= 0; c--)
            {
                Vector3 sum = Vector3.Zero;
                float used = 0f;
                foreach (var (bone, weight) in vertices[v].Weights)
                {
                    Vector3 moved = position;
                    if (chain[c].TryGetValue(bone, out var m))
                    {
                        var h = new Vector4(position, 1f);
                        moved = new Vector3(Vector4.Dot(m.X, h), Vector4.Dot(m.Y, h), Vector4.Dot(m.Z, h));
                    }
                    sum += moved * weight;
                    used += weight;
                }
                if (used > 0f) position = sum / used;
            }
            vertices[v] = vertices[v] with { Position = position };
        }
        return true;
    }
}
