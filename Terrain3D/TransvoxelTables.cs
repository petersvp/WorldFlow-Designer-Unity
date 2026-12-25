using System;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    // Eric Lengyel's unmodified MIT-licensed tables live beside Transvoxel-LICENSE.txt.
    // Read the six initializers once. Each GPU row contains the triangle count and
    // packed endpoint pairs for each triangle. Upper reuse bits apply to indexed caches.
    internal static class TransvoxelTables
    {
        const int RegularCases = 256, TransitionCases = 512;
        const int Row = 1 + 12 * 3;
        static uint[] packed;

        public static uint[] Get()
        {
            if (packed != null) return packed;
            var asset = Resources.Load<TextAsset>("wfTerrain/Transvoxel");
            if (asset == null) throw new InvalidOperationException("Missing Transvoxel tables.");
            string source = asset.text;
            var result = new uint[(RegularCases + TransitionCases) * Row];
            Pack("regular", RegularCases, 0);
            Pack("transition", TransitionCases, RegularCases);
            return packed = result;

            string Table(string name)
            {
                int start = source.IndexOf(" " + name + "[", StringComparison.Ordinal);
                start = source.IndexOf('{', start);
                return source.Substring(start + 1, source.IndexOf("};", start, StringComparison.Ordinal)-start-1);
            }

            int[] Numbers(string text)
            {
                var values = Regex.Matches(text, @"0x[0-9A-Fa-f]+|[0-9]+");
                var numbers = new int[values.Count];
                for (int i = 0; i < numbers.Length; i++)
                {
                    string value = values[i].Value;
                    numbers[i] = value.StartsWith("0x", StringComparison.Ordinal)
                        ? Convert.ToInt32(value,16) : int.Parse(value,CultureInfo.InvariantCulture);
                }
                return numbers;
            }

            void Pack(string prefix, int count, int offset)
            {
                var classes = Numbers(Table(prefix + "CellClass"));
                var cells = Numbers(Table(prefix + "CellData"));
                var vertices = Numbers(Table(prefix + "VertexData"));
                if (classes.Length != count) throw new FormatException("Invalid Transvoxel case count.");
                int edge = 0;
                for (int i = 0; i < count; ++i)
                {
                    int cursor = 0;
                    for (int k = 0; k < (classes[i] & 127); k++) cursor += 1 + 3 * (cells[cursor] & 15);
                    int header = cells[cursor++], triangles = header & 15;
                    int dst = (offset + i) * Row;
                    result[dst++] = (uint)triangles;
                    for (int t = 0; t < triangles; ++t)
                    {
                        bool inverse = (classes[i] & 128) != 0;
                        result[dst++] = (uint)vertices[edge + cells[cursor]] & 255;
                        result[dst++] = (uint)vertices[edge + cells[cursor + (inverse ? 2 : 1)]] & 255;
                        result[dst++] = (uint)vertices[edge + cells[cursor + (inverse ? 1 : 2)]] & 255;
                        cursor += 3;
                    }
                    edge += header >> 4;
                }
                if (edge != vertices.Length) throw new FormatException("Invalid Transvoxel vertex count.");
            }
        }
    }
}
