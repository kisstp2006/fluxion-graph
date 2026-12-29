// SPDX-License-Identifier: MIT OR Apache-2.0
// The library's own nodes that choose where the run goes, and remember it.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

static class FlowWriters
{
    public static readonly INodeWriter[] All = [new Choose(), new InTurn(), new AtRandom(), new Once(), new Every()];

    /// <summary>Along one of a node's ways, by its number; the last for any number past it.</summary>
    static IEnumerable<NodeWay> ByNumber(NodeCode code, NodeValue number)
    {
        int count = Catalog.WaysOf(code.Node);
        for (int i = 0; i + 1 < count; i++)
        {
            var next = new NodeLabel();
            code.JumpUnless(code.WorkOut($"number == {i}", null, ("number", number)), next);
            yield return i.ToString();
            code.Place(next);
        }
        yield return (count - 1).ToString();
    }

    sealed class Choose : INodeWriter
    {
        public string Name => "choose";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            var value = code.Input("value");
            code.Began();
            var seen = new HashSet<string>();
            foreach (var @case in code.Catalog.CasesOf(code.Node, value.Type))
            {
                string name = Module.TextOf(@case);
                if (!seen.Add(name) || name == "else") throw code.Problem($"two ways for {name}");
                var next = new NodeLabel();
                code.JumpUnless(code.WorkOut("value == case", null, ("value", value), ("case", code.Constant(value.Type, @case))), next);
                yield return name;
                code.Place(next);
            }
            yield return "else";
        }
    }

    sealed class InTurn : INodeWriter
    {
        public string Name => "in turn";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            string whole = code.Catalog.Api.Int;
            code.Began();
            if (code.Entered == "reset")
            {
                code.Keep("next", code.Constant(whole, 0));
                yield return NodeWay.End;
                yield break;
            }
            var number = code.Kept("next", whole);
            code.Keep("next", code.WorkOut($"(number + 1) % {Catalog.WaysOf(code.Node)}", whole, ("number", number)));
            foreach (var way in ByNumber(code, number)) yield return way;
        }
    }

    sealed class AtRandom : INodeWriter
    {
        public string Name => "at random";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            code.Began();
            return ByNumber(code, code.WorkOut($"floor(random() * {Catalog.WaysOf(code.Node)})", code.Catalog.Api.Int));
        }
    }

    sealed class Once : INodeWriter
    {
        public string Name => "once";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            string yesOrNo = code.Catalog.Api.Bool;
            code.Began();
            if (code.Entered == "reset")
            {
                code.Keep("done", code.Constant(yesOrNo, false));
                yield return NodeWay.End;
                yield break;
            }
            var again = new NodeLabel();
            code.JumpIf(code.Kept("done", yesOrNo), again);
            code.Keep("done", code.Constant(yesOrNo, true));
            yield return "then";
            code.Place(again);
            yield return "otherwise";
        }
    }

    sealed class Every : INodeWriter
    {
        /// <summary>A time long before any clock began.</summary>
        const double LongAgo = -1e18;

        public string Name => "every";

        public IEnumerable<NodeWay> Run(NodeCode code)
        {
            string time = code.Catalog.Api.Double;
            if (code.Entered == "reset")
            {
                code.Began();
                code.Keep("next", code.Constant(time, LongAgo));
                yield return NodeWay.End;
                yield break;
            }
            var seconds = code.Input("seconds");
            code.Began();
            var (now, next) = (code.WorkOut("now()", time), code.Kept("next", time, LongAgo));
            var early = new NodeLabel();
            // What is further off than the seconds was set when they were more, or by another clock.
            code.JumpIf(code.WorkOut("now < next && next <= now + seconds", null, ("now", now), ("next", next), ("seconds", seconds)), early);
            // Counted from when it was due, so that being late by a frame each time does not add up; but not when it missed a turn.
            code.Keep("next", code.WorkOut("now - next < seconds ? next + seconds : now + seconds", time, ("now", now), ("next", next), ("seconds", seconds)));
            yield return "then";
            code.Place(early);
            yield return "otherwise";
        }
    }
}
