// SPDX-License-Identifier: MIT OR Apache-2.0
// The small language a row says in what a node works out: names of its inputs,
// numbers, + - * / %, comparisons, && || !, "condition ? this : that", functions
// by name, and before the outcome steps with names of their own:
//
//     way = to - value; far = length(way); far <= step ? to : value + way * (step / far)
//
// Here it is read; FunctionFormula.cs writes its code.
using System.Globalization;

namespace Fluxion.Graph.Compiler;

abstract record Term;
/// <summary>A number, which is of the type of what it is worked with.</summary>
sealed record NumberTerm(double Value) : Term;
sealed record NameTerm(string Name) : Term;
/// <summary>"-" or "!" before a term.</summary>
sealed record PrefixTerm(string Sign, Term Of) : Term;
sealed record PairTerm(string Sign, Term Left, Term Right) : Term;
sealed record ChoiceTerm(Term Condition, Term Yes, Term No) : Term;
sealed record FunctionTerm(string Name, IReadOnlyList<Term> Given) : Term;

/// <summary>A formula read: its steps, each a name and what it is, and the outcome. What is wrong with it is a
/// <see cref="FormatException"/>.</summary>
sealed class Formula
{
    /// <summary>How deep one term may lie in others.</summary>
    const int Deepest = 60;

    /// <summary>The functions, and how many values each takes.</summary>
    public static readonly Dictionary<string, int> Functions = new()
    {
        ["min"] = 2, ["max"] = 2, ["abs"] = 1, ["sqrt"] = 1, ["floor"] = 1, ["ceil"] = 1, ["round"] = 1, ["sign"] = 1, ["dot"] = 2, ["length"] = 1,
        ["sin"] = 1, ["cos"] = 1, ["tan"] = 1, ["asin"] = 1, ["acos"] = 1, ["atan"] = 1, ["atan2"] = 2, ["exp"] = 1, ["log"] = 1, ["pow"] = 2,
        ["int"] = 1, ["long"] = 1, ["float"] = 1, ["double"] = 1, ["text"] = 1, ["random"] = 0, ["now"] = 0, ["there"] = 1,
    };

    /// <summary>The signs between two terms, those that hold closest last.</summary>
    static readonly string[][] Pairs = [["||"], ["&&"], ["==", "!="], ["<=", ">=", "<", ">"], ["+", "-"], ["*", "/", "%"]];

    public IReadOnlyList<(string Name, Term Is)> Steps { get; }
    public Term Outcome { get; }
    /// <summary>Whether it may come to something else each time, for the same inputs.</summary>
    public bool IsFickle { get; private set; }
    /// <summary>Whether something in it is divided, which ends the call where whole numbers are divided by nought.</summary>
    public bool Divides { get; private set; }

    readonly string text;
    readonly HashSet<string> names;
    int at, depth;

    public Formula(string text, IEnumerable<string> inputs)
    {
        this.text = text;
        names = [.. inputs];
        var steps = new List<(string, Term)>();
        while (true)
        {
            int before = at;
            if (Name() is { Length: > 0 } name && !Is("==") && Take("="))
            {
                var step = Whole();
                if (!Take(";")) throw Wrong("a \";\" after the step is missing");
                if (name == "pi" || !names.Add(name)) throw Wrong($"{name} is there already");
                steps.Add((name, step));
                continue;
            }
            at = before;
            break;
        }
        (Outcome, Steps) = (Whole(), steps);
        Skip();
        if (at < text.Length) throw Wrong($"\"{text[at]}\" is not expected");
    }

    FormatException Wrong(string what) => new($"the formula \"{text}\", at {at + 1}: {what}");

    void Skip()
    {
        while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
    }

    bool Is(string sign)
    {
        Skip();
        return string.CompareOrdinal(text, at, sign, 0, sign.Length) == 0;
    }

    bool Take(string sign)
    {
        if (!Is(sign)) return false;
        at += sign.Length;
        return true;
    }

    string Name()
    {
        Skip();
        int from = at;
        while (at < text.Length && (text[at] == '_' || char.IsAsciiLetter(text[at]) || at > from && char.IsAsciiDigit(text[at]))) at++;
        return text[from..at];
    }

    Term Whole()
    {
        if (++depth > Deepest) throw Wrong("too much lies one within the other");
        var term = Pair(0);
        if (Take("?"))
        {
            var yes = Whole();
            if (!Take(":")) throw Wrong("a \":\" is missing");
            term = new ChoiceTerm(term, yes, Whole());
        }
        depth--;
        return term;
    }

    Term Pair(int level)
    {
        if (level == Pairs.Length) return Prefixed();
        var left = Pair(level + 1);
        while (Pairs[level].FirstOrDefault(Is) is { } sign)
        {
            at += sign.Length;
            Divides |= sign is "/" or "%";
            left = new PairTerm(sign, left, Pair(level + 1));
        }
        return left;
    }

    Term Prefixed()
    {
        string sign = Take("-") ? "-" : Is("!") && Take("!") ? "!" : "";
        if (sign.Length == 0) return Single();
        if (++depth > Deepest) throw Wrong("too much lies one within the other");
        var of = Prefixed();
        depth--;
        return sign == "-" && of is NumberTerm number ? new NumberTerm(-number.Value) : new PrefixTerm(sign, of);
    }

    Term Single()
    {
        if (Take("("))
        {
            var inside = Whole();
            return Take(")") ? inside : throw Wrong("a \")\" is missing");
        }
        Skip();
        if (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.')) return Number();
        string name = Name();
        if (name.Length == 0) throw Wrong(at < text.Length ? $"\"{text[at]}\" is not expected" : "it ends too soon");
        if (Take("(")) return Function(name);
        if (name == "pi") return new NumberTerm(Math.PI);
        return names.Contains(name) ? new NameTerm(name) : throw Wrong($"no input and no step is called {name}");
    }

    Term Number()
    {
        int from = at;
        while (at < text.Length && (char.IsAsciiLetterOrDigit(text[at]) || text[at] == '.' || text[at] is '+' or '-' && text[at - 1] is 'e' or 'E')) at++;
        return double.TryParse(text.AsSpan(from, at - from), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? new NumberTerm(value) : throw Wrong($"{text[from..at]} is no number");
    }

    Term Function(string name)
    {
        if (!Functions.TryGetValue(name, out int count)) throw Wrong($"there is no function {name}");
        IsFickle |= name is "random" or "now" or "there" or "text";
        var given = new List<Term>();
        if (!Take(")"))
        {
            do given.Add(Whole());
            while (Take(","));
            if (!Take(")")) throw Wrong("a \")\" is missing");
        }
        return given.Count == count ? new FunctionTerm(name, given) : throw Wrong($"{name} takes {count} values, not {given.Count}");
    }
}
