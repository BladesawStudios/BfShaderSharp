using System.Numerics;
using System.Text;

namespace BfShaderSharp.Container;

/// <summary>A node of a name dictionary as a file stores it. The first node of a dictionary is its root, which has no name.</summary>
/// <remarks>The reference is the bit the node decides on, or all ones for the root; left and right are node numbers.</remarks>
public readonly record struct ResDictNode(uint Reference, ushort Left, ushort Right, string Key);

/// <summary>Builds the radix tree a name dictionary is stored as.</summary>
/// <remarks>
/// A key counts as one large number made of its UTF-8 bytes, the first byte the most significant, and bits are numbered
/// from the least significant. Nodes come out in the order the keys were given, after the root.
/// </remarks>
public static class ResDictBuilder
{
    private sealed class Node
    {
        public Node(BigInteger data, int bit, Node? parent)
        {
            (Data, Bit, Parent) = (data, bit, parent ?? this);
            Children = [this, this];
        }

        public BigInteger Data { get; }
        public int Bit { get; }
        public Node Parent { get; set; }
        public Node[] Children { get; }
        public int Index { get; set; }
        public string Key { get; init; } = "";
    }

    /// <summary>The order a walk of the tree meets names in, which is also the order of a file's string table: by bits, from the lowest bit of the last byte.</summary>
    public static IComparer<string> TreeOrder { get; } = Comparer<string>.Create(Compare);

    public static IReadOnlyList<ResDictNode> Build(IEnumerable<string> keys)
    {
        Node root = new(BigInteger.Zero, -1, null);
        List<Node> nodes = [root];
        foreach (string key in keys)
        {
            Node node = Insert(root, new BigInteger(Encoding.UTF8.GetBytes(key), isUnsigned: true, isBigEndian: true), key);
            node.Index = nodes.Count;
            nodes.Add(node);
        }

        return [.. nodes.Select(node => new ResDictNode(node == root ? uint.MaxValue : (uint)node.Bit, (ushort)node.Children[0].Index, (ushort)node.Children[1].Index, node.Key))];
    }

    private static int Compare(string? left, string? right)
    {
        byte[] a = Encoding.UTF8.GetBytes(left ?? ""), b = Encoding.UTF8.GetBytes(right ?? "");
        for (int i = 1; i <= Math.Max(a.Length, b.Length); i++)
        {
            int x = i <= a.Length ? a[^i] : 0, y = i <= b.Length ? b[^i] : 0;
            if (x != y) return (x >> BitOperations.TrailingZeroCount(x ^ y) & 1) == 0 ? -1 : 1;
        }

        return 0;
    }

    private static Node Insert(Node root, BigInteger data, string key)
    {
        Node current = Search(root, data);
        int bit = Mismatch(current.Data, data);
        while (bit < current.Parent.Bit) current = current.Parent;
        Node node;
        if (bit < current.Bit)
        {
            node = new Node(data, bit, current.Parent) { Key = key };
            node.Children[Bit(data, bit) ^ 1] = current;
            current.Parent.Children[Bit(data, current.Parent.Bit)] = node;
            current.Parent = node;
        }
        else if (bit > current.Bit)
        {
            node = new Node(data, bit, current) { Key = key };
            node.Children[Bit(data, bit) ^ 1] = Bit(current.Data, bit) == (Bit(data, bit) ^ 1) ? current : root;
            current.Children[Bit(data, current.Bit)] = node;
        }
        else
        {
            Node next = current.Children[Bit(data, bit)];
            int other = next == root ? Mismatch(BigInteger.Zero, data) : Mismatch(next.Data, data);
            node = new Node(data, other, current) { Key = key };
            node.Children[Bit(data, other) ^ 1] = next;
            current.Children[Bit(data, bit)] = node;
        }

        return node;
    }

    private static Node Search(Node root, BigInteger data)
    {
        Node node = root.Children[0];
        if (node == root) return root;
        while (true)
        {
            Node previous = node;
            node = node.Children[Bit(data, node.Bit)];
            if (node.Bit <= previous.Bit) return previous;
        }
    }

    private static int Bit(BigInteger data, int bit) => bit < 0 || (data >> bit).IsEven ? 0 : 1;

    // The lowest bit in which two keys differ, or -1 if they are equal.
    private static int Mismatch(BigInteger left, BigInteger right) => (left ^ right) is { IsZero: false } bits ? (int)BigInteger.TrailingZeroCount(bits) : -1;
}
