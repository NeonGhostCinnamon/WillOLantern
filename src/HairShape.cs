using System;
using System.Collections.Generic;
using System.Numerics;

namespace MapSidebar;

/// <summary>
/// Which of the doll's hair shapes is nearest a hairstyle, judged from the game's own model of it: how far it hangs,
/// and whether what hangs is gathered behind, split to the sides or all round.
/// </summary>
public static class HairShape
{
    /// <summary>1 short, 2 long, 3 ponytail, 4 twin tails, 5 bob.</summary>
    public const int Short = 1, Long = 2, Ponytail = 3, Twins = 4, Bob = 5;

    /// <summary>The nearest shape to a model's; 0 if there's nothing to judge.</summary>
    public static int Of(List<Vector3> points)
    {
        if (points.Count == 0)
            return 0;

        float top = float.MinValue, bottom = float.MaxValue;
        foreach (var p in points)
            (top, bottom) = (Math.Max(top, p.Y), Math.Min(bottom, p.Y));

        // What hangs a quarter of a metre below the crown is past the chin.
        int low = 0, middle = 0, sides = 0;
        foreach (var p in points)
        {
            if (p.Y >= top - 0.25f)
                continue;
            low++;
            if (Math.Abs(p.X) < 0.035f)
                middle++;
            else if (Math.Abs(p.X) > 0.07f)
                sides++;
        }

        if (low * 100 < points.Count * 4)
            return top - bottom >= 0.235f ? Bob : Short;
        if (middle * 100 >= low * 60)
            return Ponytail;
        return sides * 100 >= low * 80 && middle * 100 <= low * 5 ? Twins : Long;
    }

    /// <summary>The corners of the finest model in a model file; empty if it isn't laid out as expected.</summary>
    public static List<Vector3> Points(byte[] file)
    {
        var points = new List<Vector3>();
        try
        {
            ushort U16(int at) => BitConverter.ToUInt16(file, at);
            uint U32(int at) => BitConverter.ToUInt32(file, at);
            var declarations = U16(12);
            var vertexStart = (int)U32(16);
            var at = 68 + (declarations * 136);
            at += 8 + (int)U32(at + 4);
            var header = at;
            var (elementIds, extraLods) = (U16(header + 24), (file[header + 27] & 0x10) != 0);
            at += 56 + (elementIds * 32);
            var (firstMesh, meshCount) = (U16(at), U16(at + 2));
            at += 3 * 60;
            if (extraLods)
                at += 3 * 40;
            for (var mesh = firstMesh; mesh < firstMesh + meshCount && mesh < declarations; mesh++)
            {
                var entry = at + (mesh * 36);
                var count = U16(entry);
                for (var element = 0; element < 17; element++)
                {
                    var describes = 68 + (mesh * 136) + (element * 8);
                    var (stream, offset, type, usage) = (file[describes], file[describes + 1], file[describes + 2], file[describes + 3]);
                    if (stream == 255)
                        break;
                    if (usage != 0 || stream > 2)
                        continue;

                    var buffer = vertexStart + (int)U32(entry + 20 + (stream * 4));
                    var stride = file[entry + 32 + stream];
                    for (var i = 0; i < count; i++)
                    {
                        var v = buffer + (i * stride) + offset;
                        points.Add(type == 14
                            ? new Vector3((float)BitConverter.ToHalf(file, v), (float)BitConverter.ToHalf(file, v + 2),
                                (float)BitConverter.ToHalf(file, v + 4))
                            : new Vector3(BitConverter.ToSingle(file, v), BitConverter.ToSingle(file, v + 4), BitConverter.ToSingle(file, v + 8)));
                    }

                    break;
                }
            }
        }
        catch (ArgumentException)
        {
            points.Clear();
        }
        catch (IndexOutOfRangeException)
        {
            points.Clear();
        }

        return points;
    }
}
