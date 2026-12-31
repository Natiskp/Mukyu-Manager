using System.IO;

namespace TNC.ModManager;

internal sealed record SpriteAnimationFrame(int Tick, int Cell, bool MirrorX);
internal sealed record SpriteAnimation(int Script, SpriteAnimationFrame[] Frames, int Duration, int? LoopStart)
{
    internal SpriteAnimationFrame? FrameAt(int elapsed)
    {
        if (elapsed >= Duration)
        {
            if (LoopStart is not int loop || loop >= Duration) return null;
            elapsed = loop + (elapsed - loop) % (Duration - loop);
        }
        return Frames.LastOrDefault(frame => frame.Tick <= elapsed);
    }
}

internal static class SpriteAnimationCatalog
{
    internal static SpriteAnimation[] Read(byte[] bytes)
    {
        if (bytes.Length < 64) throw new InvalidDataException("ANM");
        int spriteCount = BitConverter.ToInt32(bytes, 0);
        int scriptCount = BitConverter.ToInt32(bytes, 4);
        if (spriteCount is < 1 or > 4096 || scriptCount is < 0 or > 4096 ||
            64L + spriteCount * 4L + scriptCount * 8L > bytes.Length)
            throw new InvalidDataException("ANM");

        var cellIds = new Dictionary<int, int>();
        for (int i = 0; i < spriteCount; i++)
        {
            int offset = BitConverter.ToInt32(bytes, 64 + i * 4);
            if (offset < 0 || offset > bytes.Length - 20) throw new InvalidDataException("ANM");
            cellIds[BitConverter.ToInt32(bytes, offset)] = i;
        }

        var result = new List<SpriteAnimation>();
        for (int i = 0; i < scriptCount; i++)
        {
            int table = 64 + spriteCount * 4 + i * 8;
            int script = BitConverter.ToInt32(bytes, table);
            int start = BitConverter.ToInt32(bytes, table + 4);
            int end = i + 1 < scriptCount ? BitConverter.ToInt32(bytes, table + 12) : bytes.Length;
            if (start < 0 || end <= start || end > bytes.Length) throw new InvalidDataException("ANM");

            var frames = new List<SpriteAnimationFrame>();
            var instructionTicks = new Dictionary<int, int>();
            bool mirror = false, unknownCell = false;
            int? current = null, loopStart = null;
            int duration = 0;
            for (int offset = start; offset + 4 <= end;)
            {
                int tick = BitConverter.ToUInt16(bytes, offset);
                int opcode = bytes[offset + 2], size = bytes[offset + 3];
                if (offset + 4 + size > end) throw new InvalidDataException("ANM");
                instructionTicks[offset - start] = tick;
                duration = Math.Max(duration, tick);
                bool changed = false;
                if (opcode == 1 && size == 4)
                {
                    if (!cellIds.TryGetValue(BitConverter.ToInt32(bytes, offset + 4), out int cell))
                    {
                        unknownCell = true;
                        break;
                    }
                    current = cell;
                    changed = true;
                }
                else if (opcode == 7)
                {
                    mirror = !mirror;
                    changed = true;
                }
                else if (opcode == 5 && size == 4)
                {
                    int target = BitConverter.ToInt32(bytes, offset + 4);
                    if (instructionTicks.TryGetValue(target, out int loop) && loop < tick) loopStart = loop;
                    break;
                }
                else if (opcode is 0 or 15) break;

                if (changed && current is int index)
                {
                    var frame = new SpriteAnimationFrame(tick, index, mirror);
                    if (frames.Count > 0 && frames[^1].Tick == tick) frames[^1] = frame;
                    else frames.Add(frame);
                }
                offset += 4 + size;
            }

            if (unknownCell || frames.Select(frame => (frame.Cell, frame.MirrorX)).Distinct().Count() < 2)
                continue;
            int first = frames[0].Tick;
            duration = Math.Max(duration, frames[^1].Tick + 1) - first;
            int? normalizedLoop = loopStart.HasValue ? Math.Max(0, loopStart.Value - first) : null;
            result.Add(new(script, frames.Select(frame => frame with { Tick = frame.Tick - first }).ToArray(),
                duration, normalizedLoop));
        }
        return result.ToArray();
    }
}
