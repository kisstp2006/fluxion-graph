// SPDX-License-Identifier: MIT OR Apache-2.0
// What an editor shows of a node: its title, its sign and its sockets in words.
using System.Text;

namespace Fluxion.Graph.Compiler;

public sealed partial class Catalog
{
    /// <summary>What a node is titled on the canvas.</summary>
    public string Title(Node n) => Nodes.Find(n.Kind) is not { } row ? n.Kind : row.Symbol.Length > 0 ? row.Symbol : TitleOf(row, n.Member, n.Type);

    string TitleOf(NodeKind row, string member, string type)
    {
        string named = row.For switch
        {
            OfferedFor.Functions => Api.Function(member) is { } fn ? fn.Node.Title.Length > 0 ? fn.Node.Title : InWords(fn.Name) : InWords(member),
            OfferedFor.Events => Api.Event(member)?.Node.Title is { Length: > 0 } title ? title : member,
            OfferedFor.Components => Api.Component(member)?.Node.Title is { Length: > 0 } title ? title : member,
            _ => member,
        };
        return row.Title.Replace("{member}", named).Replace("{type}", type);
    }

    /// <summary>A name as words: "PlayOneShot", "play_one_shot" and "Sound.PlayOneShot" are "Play one shot"; "SetFPS" is "Set
    /// FPS".</summary>
    public static string InWords(string name)
    {
        name = name[(name.LastIndexOf('.') + 1)..];
        var words = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            bool isLarge = char.IsUpper(c), isNextSmall = i + 1 < name.Length && char.IsLower(name[i + 1]);
            bool begins = i > 0 && (isLarge && (char.IsLower(name[i - 1]) || isNextSmall) || char.IsDigit(c) && !char.IsDigit(name[i - 1]));
            if (c == '_' || begins && words.Length > 0 && words[^1] != ' ')
            {
                if (words.Length > 0 && words[^1] != ' ') words.Append(' ');
                if (c == '_') continue;
            }
            // A word of capitals is left as it is.
            words.Append(words.Length == 0 ? char.ToUpperInvariant(c) : isLarge && isNextSmall ? char.ToLowerInvariant(c) : c);
        }
        return words.ToString();
    }
}
