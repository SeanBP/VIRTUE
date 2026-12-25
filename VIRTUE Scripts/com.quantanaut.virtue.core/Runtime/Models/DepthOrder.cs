using System;
using System.Runtime.InteropServices;

namespace VirtueCore.Models
{
    // The working arrays of a back-to-front sort (DepthSorter, the event
    // GlowBatch), kept from sort to sort: a large batch is re-sorted many times
    // a second while the camera moves, and new arrays each time (megabytes for
    // 100,000 pieces) would bring on garbage collection pauses.
    //
    // One sort at a time: the caller fills Keys (Key of each piece's distance),
    // then Finish gives the indices, which stay the caller's until it starts
    // the next sort (both callers start one only after the last order has gone
    // to the graphics card).
    public sealed class DepthOrder
    {
        public readonly uint[] Keys;
        private readonly uint[] keysB;
        private readonly int[] order, orderB;
        private readonly int[] count = new int[256];
        private readonly int[] indices;

        public DepthOrder(int n)
        {
            Keys = new uint[n];
            keysB = new uint[n];
            order = new int[n];
            orderB = new int[n];
            indices = new int[6 * n];
        }

        // Far first: the key of -d (d a squared distance, or a distance along
        // the view), its float bits made to sort as unsigned.
        public static uint Key(float d)
        {
            uint b = new FloatBits { value = -d }.bits;
            return (b & 0x80000000u) != 0 ? ~b : b | 0x80000000u;
        }

        // The pieces' six indices each, in key order: piece i's corners are
        // 4i + quad[k].
        public int[] Finish(int[] quad)
        {
            int n = Keys.Length;
            for (int i = 0; i < n; i++) order[i] = i;
            uint[] k = Keys, tk = keysB;
            int[] o = order, to = orderB;
            for (int shift = 0; shift < 32; shift += 8)
            {
                Array.Clear(count, 0, 256);
                for (int i = 0; i < n; i++) count[(k[i] >> shift) & 255]++;
                int sum = 0;
                for (int b = 0; b < 256; b++) { int c = count[b]; count[b] = sum; sum += c; }
                for (int i = 0; i < n; i++) { int p = count[(k[i] >> shift) & 255]++; tk[p] = k[i]; to[p] = o[i]; }
                uint[] sk = k; k = tk; tk = sk;
                int[] so = o; o = to; to = so;
            }
            // (four passes: the sorted order is back in `order`)
            for (int i = 0; i < n; i++)
            {
                int v = 4 * order[i], q = 6 * i;
                for (int j = 0; j < 6; j++) indices[q + j] = v + quad[j];
            }
            return indices;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float value;
            [FieldOffset(0)] public uint bits;
        }
    }
}
