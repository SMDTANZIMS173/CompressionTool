using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
namespace HuffManCompressionTool1
{
    // HuffmanCompressor.cs

    class Program
    {
        static void Main(string[] args)
        {
            if (args.Length < 3)
            {
                PrintUsage();
                return;
            }

            var cmd = args[0].ToLowerInvariant();
            var input = args[1];
            var output = args[2];

            if (cmd == "compress")
            {
                Huffman.Compress(input, output);
            }
            else if (cmd == "decompress")
            {
                Huffman.Decompress(input, output);
            }
            else
            {
                PrintUsage();
            }
            Console.ReadLine();
        }

        static void PrintUsage()
        {
            Console.WriteLine("Usage:");
            Console.WriteLine("  HuffmanCompressor compress <inputFile> <outputFile>");
            Console.WriteLine("  HuffmanCompressor decompress <inputFile> <outputFile>");
            Console.ReadLine();
        }
    }

    class Node
    {
        public byte? Symbol;      // null for internal nodes
        public long Frequency;
        public Node Left, Right;
        public Node(byte? symbol, long freq) { Symbol = symbol; Frequency = freq; }
        public bool IsLeaf => Left == null && Right == null && Symbol.HasValue;
    }

    static class Huffman
    {
        // -------------------------
        // Public compress/decompress
        // -------------------------
        public static void Compress(string inputPath, string outputPath)
        {
            var inputBytes = File.ReadAllBytes(inputPath);
            if (inputBytes.Length == 0)
            {
                // write empty file with header
                using (var fs = File.Create(outputPath))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(Encoding.ASCII.GetBytes("HUF1"));
                    bw.Write((long)0); // original length
                    bw.Write((int)0);  // tree size
                    bw.Write((long)0); // bit count
                }
                Console.WriteLine("Input empty — wrote empty compressed file.");
                return;
            }

            // 1) Frequency count using hashmap (Dictionary)
            var freq = new Dictionary<byte, long>();
            foreach (var b in inputBytes)
                freq[b] = freq.TryGetValue(b, out var v) ? v + 1 : 1;

            // 2) Build tree WITHOUT priority queue — linear scan over the node list repeatedly
            var root = BuildTreeUsingHashmapScan(freq);

            // 3) Build code map
            var codeMap = new Dictionary<byte, string>();
            BuildCodeMap(root, "", codeMap);

            // 4) Serialize tree (byte-aligned pre-order)
            byte[] treeBytes;
            using (var ms = new MemoryStream())
            using (var tw = new BinaryWriter(ms))
            {
                SerializeTree(root, tw);
                tw.Flush();
                treeBytes = ms.ToArray();
            }

            // 5) Encode data to a memory stream (pack bits)
            byte[] compressedBytes;
            long totalBits;
            using (var compMs = new MemoryStream())
            {
                var bitWriter = new BitWriter(compMs);
                foreach (var b in inputBytes)
                {
                    string code = codeMap[b];
                    foreach (char c in code)
                        bitWriter.WriteBit(c == '1');
                }
                bitWriter.Flush();
                totalBits = bitWriter.TotalBits;
                compressedBytes = compMs.ToArray();
            }

            // 6) Write file: magic, origLen, treeSize+treeBytes, bitCount, compressed bytes
            using (var fs = File.Create(outputPath))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(Encoding.ASCII.GetBytes("HUF1"));      // magic
                bw.Write((long)inputBytes.Length);             // original length
                bw.Write((int)treeBytes.Length);               // tree size
                bw.Write(treeBytes);                           // tree
                bw.Write((long)totalBits);                     // number of valid bits in compressed body
                bw.Write(compressedBytes);                     // compressed payload (byte-aligned, possibly padded)
            }

            // compute actual compressed file size
            long finalFileSize = new FileInfo(outputPath).Length;

            double ratio = (1.0 - ((double)finalFileSize / Math.Max(1, inputBytes.Length))) * 100.0;

            Console.WriteLine($"Compressed '{inputPath}' -> '{outputPath}'");
            Console.WriteLine($"Original size: {inputBytes.Length} bytes");
            Console.WriteLine($"Compressed file size: {finalFileSize} bytes (including header + tree + data)");
            Console.WriteLine($"Space saved ≈ {ratio:F2}%");
        }

        public static void Decompress(string inputPath, string outputPath)
        {
            using (var fs = File.OpenRead(inputPath))
            using (var br = new BinaryReader(fs))
            {
                var magic = br.ReadBytes(4);
                if (Encoding.ASCII.GetString(magic) != "HUF1")
                    throw new InvalidDataException("Not a valid HUF file (magic mismatch).");

                long originalLength = br.ReadInt64();
                int treeSize = br.ReadInt32();
                byte[] treeBytes = treeSize > 0 ? br.ReadBytes(treeSize) : Array.Empty<byte>();
                long bitCount = br.ReadInt64();

                Node root = null;
                if (treeBytes.Length > 0)
                {
                    using (var ms = new MemoryStream(treeBytes))
                    using (var tr = new BinaryReader(ms))
                    {
                        root = DeserializeTree(tr);
                    }
                }

                using (var outFs = File.Create(outputPath))
                {
                    if (originalLength == 0)
                    {
                        // nothing to write
                        Console.WriteLine("Decompressed empty file.");
                        return;
                    }

                    if (root == null)
                    {
                        throw new InvalidDataException("Huffman tree missing in file.");
                    }

                    // special case: single-symbol file (root is leaf)
                    if (root.IsLeaf)
                    {
                        byte sym = root.Symbol.Value;
                        var buffer = new byte[4096];
                        long remaining = originalLength;
                        while (remaining > 0)
                        {
                            int chunk = (int)Math.Min(buffer.Length, remaining);
                            for (int i = 0; i < chunk; i++) buffer[i] = sym;
                            outFs.Write(buffer, 0, chunk);
                            remaining -= chunk;
                        }
                        Console.WriteLine($"Decompressed single-symbol file to '{outputPath}'.");
                        return;
                    }

                    // normal case: decode bits
                    var bitReader = new BitReader(br.BaseStream);
                    Node node = root;
                    long bitsRead = 0;
                    while (bitsRead < bitCount)
                    {
                        int bit = bitReader.ReadBit();
                        if (bit == -1) break; // premature end (should not happen if file valid)
                        node = bit == 0 ? node.Left : node.Right;
                        if (node.IsLeaf)
                        {
                            outFs.WriteByte(node.Symbol.Value);
                            node = root;
                        }
                        bitsRead++;
                    }
                }
            }

            Console.WriteLine($"Decompressed '{inputPath}' -> '{outputPath}'");
        }

        // -------------------------
        // Helper methods & classes
        // -------------------------
        private static Node BuildTreeUsingHashmapScan(Dictionary<byte, long> freq)
        {
            var nodes = new List<Node>();
            foreach (var kv in freq)
                nodes.Add(new Node(kv.Key, kv.Value));

            if (nodes.Count == 0) return null;
            if (nodes.Count == 1) return nodes[0];

            // Repeatedly pick two smallest frequency nodes by linear scan
            while (nodes.Count > 1)
            {
                int min1 = 0;
                for (int i = 1; i < nodes.Count; i++)
                    if (nodes[i].Frequency < nodes[min1].Frequency)
                        min1 = i;

                Node n1 = nodes[min1];
                nodes.RemoveAt(min1);

                int min2 = 0;
                for (int i = 1; i < nodes.Count; i++)
                    if (nodes[i].Frequency < nodes[min2].Frequency)
                        min2 = i;

                Node n2 = nodes[min2];
                nodes.RemoveAt(min2);

                // create parent (your choice which child is left/right — keep deterministic: n1 then n2)
                var parent = new Node(null, n1.Frequency + n2.Frequency)
                {
                    Left = n1,
                    Right = n2
                };
                nodes.Add(parent);
            }

            return nodes[0];
        }

        private static void BuildCodeMap(Node node, string prefix, Dictionary<byte, string> map)
        {
            if (node.IsLeaf)
            {
                // if tree has single symbol prefix could be empty string; assign "0"
                map[node.Symbol.Value] = prefix.Length > 0 ? prefix : "0";
                return;
            }
            BuildCodeMap(node.Left, prefix + "0", map);
            BuildCodeMap(node.Right, prefix + "1", map);
        }

        private static void SerializeTree(Node node, BinaryWriter bw)
        {
            // Preorder byte-aligned:
            // leaf => write (byte)1 then symbol (byte)
            // internal => write (byte)0 then left subtree then right subtree
            if (node.IsLeaf)
            {
                bw.Write((byte)1);
                bw.Write(node.Symbol.Value);
                return;
            }
            bw.Write((byte)0);
            SerializeTree(node.Left, bw);
            SerializeTree(node.Right, bw);
        }

        private static Node DeserializeTree(BinaryReader br)
        {
            byte flag = br.ReadByte();
            if (flag == 1)
            {
                byte sym = br.ReadByte();
                return new Node(sym, 0);
            }
            else
            {
                var left = DeserializeTree(br);
                var right = DeserializeTree(br);
                var parent = new Node(null, 0) { Left = left, Right = right };
                return parent;
            }
        }

        // Bit writer/reader (MSB-first within a byte)
        class BitWriter : IDisposable
        {
            private Stream _stream;
            private int _currentByte = 0;
            private int _bitCount = 0; // how many bits currently in currentByte (0-7)
            private long _totalBits = 0;
            public BitWriter(Stream stream) { _stream = stream; }

            public void WriteBit(bool one)
            {
                if (one) _currentByte |= (1 << (7 - _bitCount)); // set MSB first
                _bitCount++;
                _totalBits++;
                if (_bitCount == 8)
                {
                    _stream.WriteByte((byte)_currentByte);
                    _currentByte = 0;
                    _bitCount = 0;
                }
            }

            public void Flush()
            {
                if (_bitCount > 0)
                {
                    _stream.WriteByte((byte)_currentByte);
                    _currentByte = 0;
                    _bitCount = 0;
                }
                _stream.Flush();
            }

            public long TotalBits => _totalBits;

            public void Dispose() => Flush();
        }

        class BitReader
        {
            private Stream _stream;
            private int _currentByte = -1;
            private int _bitPos = 8; // 0..7 valid; 8 means need to read new byte

            public BitReader(Stream stream) { _stream = stream; }

            // returns 0 or 1, or -1 if stream ended
            public int ReadBit()
            {
                if (_bitPos == 8)
                {
                    _currentByte = _stream.ReadByte();
                    if (_currentByte == -1) return -1;
                    _bitPos = 0;
                }
                int bit = (_currentByte >> (7 - _bitPos)) & 1;
                _bitPos++;
                return bit;
            }
        }
    }

}
