using Godot;
using System.Collections.Generic;

public partial class CaveInstance
{
    // Share collision triangles between overlapping rooms, without retaining visual arrays.
    private readonly Dictionary<int, Queue<Chunk>> _roomFaces = new();

    private void KeepRoomFaces(Chunk chunk)
    {
        Chunk collision = null;
        for (int i = 0; i < _rooms.Count; i++)
        {
            var box = new Aabb(_rooms[i] - _meshOrigin - _roomHalf, 2 * _roomHalf).Grow(TunnelCellSize);
            if (!chunk.Bounds.Intersects(box)) continue;
            collision ??= new Chunk { Bounds = chunk.Bounds, Physics = chunk.Physics };
            if (!_roomFaces.TryGetValue(i, out var faces)) _roomFaces[i] = faces = new();
            faces.Enqueue(collision);
        }
    }

    private void RegisterRooms()
    {
        if (_settings.GetParent() is not NetworkManager world) return;
        foreach (var (index, faces) in _roomFaces)
        {
            var room = _rooms[index];
            float Sample(Vector2 p, float clearance)
            {
                var start = new Vector3(p.X, room.Y, p.Y) - _meshOrigin;
                float reach = _roomHalf.Y + TunnelCellSize;
                if (!Trace(faces, start, Vector3.Down, reach, out var floor, out var normal) || normal.Y < 0.6f ||
                    !Trace(faces, start, Vector3.Up, reach, out var ceiling, out _) ||
                    ceiling.Y - floor.Y < clearance) return float.NaN;
                return floor.Y + _meshOrigin.Y;
            }
            float radius = world.RegisterStructure(new CaveStructure(this, room, Mathf.Min(_roomHalf.X, _roomHalf.Z),
                $"Dungeon_Cave_{Region.X}_{Region.Y}_{index}", unchecked((uint)(_oreSeed ^ index * 83492791)), Sample));
            if (radius <= 0) continue;
            foreach (var deposits in _deposits.Values)
            for (int i = deposits.Positions.Count - 1; i >= 0; i--)
            {
                var offset = deposits.Positions[i] + _meshOrigin - room;
                if (Mathf.Abs(offset.Y) > _roomHalf.Y + 1 ||
                    new Vector2(offset.X, offset.Z).Length() > radius + 0.5f) continue;
                deposits.Positions.RemoveAt(i);
                deposits.Normals.RemoveAt(i);
                deposits.Ids.RemoveAt(i);
            }
        }
    }
}
