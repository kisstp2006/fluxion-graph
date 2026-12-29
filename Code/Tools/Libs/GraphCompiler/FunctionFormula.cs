// SPDX-License-Identifier: MIT OR Apache-2.0
// A formula's code: math in each type, one term after another. A number written
// in it is of the type of what it is worked with; whole numbers worked with
// fractions become doubles, a number worked with a vector is worked with each of
// its floats. Of "condition ? this : that" only one is worked out, and so is
// what follows && and ||.
using System.Text.Json.Nodes;

namespace Fluxion.Graph.Compiler;

/// <summary>A term worked out: a value, or a number that has no type yet.</summary>
readonly record struct Part(Val? Value, double Number = 0);

sealed partial class FunctionCompiler
{
    /// <summary>What a formula gives, for the values of these names; of type <paramref name="want"/>, if one is wanted.</summary>
    Val WorkOut(Formula formula, Dictionary<string, Val> names, TypeInfo? want)
    {
        foreach (var (name, term) in formula.Steps) names[name] = Typed(WorkOut(term, names));
        var outcome = WorkOut(formula.Outcome, names);
        if (want == null) return Typed(outcome);
        return outcome.Value is { } value ? Cast(value, want) : NumberOf(outcome.Number, want);
    }

    Part WorkOut(Term term, Dictionary<string, Val> names)
    {
        switch (term)
        {
            case NumberTerm number: return new(null, number.Value);
            case NameTerm name: return new(names[name.Name]);
            case PrefixTerm { Sign: "!" } not:
            {
                var d = Alloc(Type(api.Bool));
                Op(Graph.Op.NotB, d, Cast(Typed(WorkOut(not.Of, names)), d.Type));
                return new(d);
            }
            case PrefixTerm minus:
            {
                var of = WorkOut(minus.Of, names);
                return of.Value is { } value ? new(One("neg", value)) : new(null, -of.Number);
            }
            case ChoiceTerm choice: return new(Chosen(choice, names));
            case PairTerm { Sign: "&&" or "||" } pair: return new(Both(pair, names));
            case PairTerm pair:
            {
                var (a, b) = (WorkOut(pair.Left, names), WorkOut(pair.Right, names));
                if (a.Value != null || b.Value != null) return new(Combined(NamesOfSigns[pair.Sign], a, b));
                return pair.Sign switch
                {
                    "+" => new(null, a.Number + b.Number),
                    "-" => new(null, a.Number - b.Number),
                    "*" => new(null, a.Number * b.Number),
                    "/" => new(null, a.Number / b.Number),
                    _ => new(Combined(NamesOfSigns[pair.Sign], new(Typed(a)), b)),
                };
            }
            case FunctionTerm function: return new(Function(function, names));
            default: throw new InvalidOperationException();
        }
    }

    static readonly Dictionary<string, string> NamesOfSigns = new()
    {
        ["+"] = "add", ["-"] = "sub", ["*"] = "mul", ["/"] = "div", ["%"] = "mod", ["=="] = "eq", ["!="] = "ne", ["<"] = "lt", ["<="] = "le", [">"] = "gt", [">="] = "ge",
    };

    /// <summary>One without a type yet is a double.</summary>
    Val Typed(Part v) => v.Value ?? NumberOf(v.Number, Type(api.Double));

    /// <summary>A number as a constant of a type: in each of a vector's floats. One the type does not hold becomes what a value
    /// does that is turned into it.</summary>
    Val NumberOf(double number, TypeInfo t)
    {
        int floats = Floats(t, api);
        if (floats == 0 && Class(t) is not (Sc.None or Sc.F64) && !(t.IsWhole ? Module.Holds(t, Math.Truncate(number)) : float.IsFinite((float)number)))
            return Cast(NumberOf(number, Type(api.Double)), t);
        if (floats == 0) return Constant(t, t.IsWhole ? (JsonNode)(long)number : number);
        var bytes = new byte[t.Size];
        for (int i = 0; i < floats; i++) BitConverter.TryWriteBytes(bytes.AsSpan(4 * i), (float)number);
        return new(Constant(bytes, t.Alignment), t);
    }

    /// <summary>One of two, the other not worked out.</summary>
    Val Chosen(ChoiceTerm choice, Dictionary<string, Val> names)
    {
        var (no, done) = (new Label(), new Label());
        Op(Graph.Op.Jf, Cast(Typed(WorkOut(choice.Condition, names)), Type(api.Bool)), no);
        // A number is of the type of the other way, which is known once that is worked out: so it goes second.
        var (first, second) = (choice.Yes, choice.No);
        if (IsNumber(first) && !IsNumber(second))
        {
            (first, second) = (second, first);
            var yes = new Label();
            Op(Graph.Op.Jmp, yes);
            Bind(no);
            no = yes;
        }
        var a = Typed(WorkOut(first, names));
        var r = Alloc(a.Type);
        Move(r, a);
        Op(Graph.Op.Jmp, done);
        Bind(no);
        var b = WorkOut(second, names);
        var t = CommonType(a.Type, b);
        if (t.Name == a.Type.Name)
        {
            Move(r, In(b, t));
            Bind(done);
            return r;
        }
        // Known only now that the first is worked out already: what it gave is brought to the type of both on the way out.
        var (common, end) = (Alloc(t), new Label());
        Move(common, In(b, t));
        Op(Graph.Op.Jmp, end);
        Bind(done);
        Move(common, In(new(r), t));
        Bind(end);
        return common;
    }

    static bool IsNumber(Term term) => term switch
    {
        NumberTerm => true,
        PrefixTerm { Sign: "-" } minus => IsNumber(minus.Of),
        PairTerm { Sign: "+" or "-" or "*" or "/" } pair => IsNumber(pair.Left) && IsNumber(pair.Right),
        ChoiceTerm choice => IsNumber(choice.Yes) && IsNumber(choice.No),
        _ => false,
    };

    Val Both(PairTerm pair, Dictionary<string, Val> names)
    {
        var t = Type(api.Bool);
        var a = Cast(Typed(WorkOut(pair.Left, names)), t);
        var r = Alloc(t);
        if (pair.Right is NameTerm right)
        {
            Op(pair.Sign == "&&" ? Graph.Op.AndB : Graph.Op.OrB, r, a, Cast(names[right.Name], t));
            return r;
        }
        var done = new Label();
        Move(r, a);
        Op(pair.Sign == "&&" ? Graph.Op.Jf : Graph.Op.Jt, r, done);
        Move(r, Cast(Typed(WorkOut(pair.Right, names)), t));
        Bind(done);
        return r;
    }

    Val Function(FunctionTerm function, Dictionary<string, Val> names)
    {
        var given = function.Given.Select(term => WorkOut(term, names)).ToArray();
        switch (function.Name)
        {
            case "random" or "now":
            {
                var d = Alloc(Type(api.Double));
                Op(function.Name == "now" ? Graph.Op.Now : Graph.Op.Rand, d);
                return d;
            }
            case "there":
            {
                var d = Alloc(Type(api.Bool));
                Op(Graph.Op.There, d, Cast(Typed(given[0]), Type(api.Handle)));
                return d;
            }
            case "text": return TextOf(Typed(given[0]), null);
            case "int" or "long" or "float" or "double":
            {
                var t = Type(function.Name switch { "int" => api.Int, "long" => api.Long, "float" => api.Float, _ => api.Double });
                return given[0].Value is { } value ? Cast(value, t) : NumberOf(given[0].Number, t);
            }
        }
        return given.Length == 2 ? Combined(function.Name, given[0], given[1]) : One(function.Name, Typed(given[0]));
    }

    // ------------------------------------------------------------------ one value

    static readonly Dictionary<string, Calc> Calcs = Enum.GetValues<Calc>().ToDictionary(calc => calc.ToString().ToLowerInvariant());

    CompileError NotOf(string what, TypeInfo t) => Error($"{what} does not work on a {t.Name}");

    /// <summary>What a function of one value gives: of the same type, but a vector's length.</summary>
    Val One(string op, Val a)
    {
        var t = a.Type;
        if (t == Module.Unknown) return Broken();
        int floats = Floats(t, api);
        if (floats > 0)
        {
            if (op == "length")
            {
                var length = Alloc(Type(api.Float));
                Op(Graph.Op.VLen, length, a, floats);
                return length;
            }
            var r = Alloc(t);
            if (op == "neg") Op(Graph.Op.VNeg, r, a, floats);
            else
                for (int i = 0; i < floats; i++) Move(FloatOf(r, i), One(op, FloatOf(a, i)));
            return r;
        }
        Sc c = Class(t);
        if (op == "length") op = "abs";
        if (op == "sign")
        {
            // One less the one of "below nought" and "above nought", which are 0 or 1.
            var (above, below) = (Combined("lt", new(null), new(a)), Combined("lt", new(a), new(null)));
            var number = c is Sc.F32 or Sc.F64 || SizeOf(c) == 4 ? Type(api.Int) : ScalarType(c);
            return Cast(Combined("sub", new(Cast(above, number)), new(Cast(below, number))), t);
        }
        switch (c)
        {
            case Sc.None or Sc.B: throw NotOf(op, t);
            case Sc.F32 or Sc.F64:
            {
                var r = Alloc(t);
                if (Calcs.TryGetValue(op, out var calc)) Op(OpOf("calc", c), r, a, Zero(c), (uint)calc);
                else Op(OpOf(op, c), r, a);
                return r;
            }
        }
        if (op is "floor" or "ceil" or "round" || op == "abs" && !t.IsSigned) return a;
        // Of a whole number what only a fraction can say is a double.
        if (op is not ("neg" or "abs")) return One(op, Cast(a, Type(api.Double)));
        var x = Worked(a);
        var whole = Alloc(ScalarType(c));
        Op(OpOf("neg", c), whole, x);
        if (op == "abs") Op(OpOf("max", c), whole, whole, x);
        return whole with { Type = t };
    }

    /// <summary>One of a vector's floats.</summary>
    Val FloatOf(Val vector, int i) => new(vector.Slot.At(4 * i), Type(api.Float), vector.Changes);

    // ------------------------------------------------------------------ two values

    /// <summary>What comes of two values, brought to one type.</summary>
    Val Combined(string op, Part left, Part right)
    {
        if (left.Value?.Type == Module.Unknown || right.Value?.Type == Module.Unknown) return Broken();
        // A vector by a number is one instruction.
        if (op is "mul" or "div" && left.Value is { } vector && Floats(vector.Type, api) is > 0 and var floats &&
            (right.Value is not { } by || Floats(by.Type, api) == 0))
        {
            var number = right.Value is { } known ? Cast(known, Type(api.Float)) : NumberOf(op == "div" ? 1 / right.Number : right.Number, Type(api.Float));
            if (op == "div" && right.Value != null) number = Combined("div", new(null, 1), new(number));
            var scaled = Alloc(vector.Type);
            Op(Graph.Op.VScale, scaled, vector, number, floats);
            return scaled;
        }
        if (op == "mul" && right.Value is { } other && Floats(other.Type, api) > 0 && (left.Value is not { } first || Floats(first.Type, api) == 0)) return Combined(op, right, left);
        var (a, b) = InOneType(left, right);
        return Two(op, a, b);
    }

    (Val, Val) InOneType(Part left, Part right)
    {
        if (left.Value is not { } a)
        {
            if (right.Value == null) return InOneType(new(Typed(left)), right);
            var (y, x) = InOneType(right, left);
            return (x, y);
        }
        var t = CommonType(a.Type, right);
        return (In(left, t), In(right, t));
    }

    /// <summary>The type a value of type <paramref name="t"/> and another one, or a number, are both brought to.</summary>
    TypeInfo CommonType(TypeInfo t, Part other)
    {
        if (other.Value is not { } value)
        {
            if (t.IsWhole && !IsHeld(t, other.Number)) return Type(IsHeld(Type(api.Long), other.Number) ? api.Long : api.Double);
            return Class(t) == Sc.F32 && !float.IsFinite((float)other.Number) ? Type(api.Double) : t;
        }
        if (t.Name == value.Type.Name || value.Type == Module.Unknown || t == Module.Unknown) return t;
        bool isVector = Floats(t, api) > 0;
        if (isVector != Floats(value.Type, api) > 0) return isVector ? t : value.Type;
        // Two whole numbers in one that holds both; two fractions in the finer; one of each in a double.
        return Type(t.IsWhole && value.Type.IsWhole ? api.Long : api.Double);
    }

    /// <summary>Whether a number is whole, and one of those a whole type has.</summary>
    static bool IsHeld(TypeInfo t, double number)
    {
        const int MostBits = 63;
        double above = Math.Pow(2, Math.Min(t.IsSigned ? 8 * t.Size - 1 : 8 * t.Size, MostBits));
        return number == Math.Floor(number) && number < above && number >= (t.IsSigned ? -above : 0);
    }

    /// <summary>A term as a value of a type, a number in each of a vector's floats.</summary>
    Val In(Part part, TypeInfo t) => part.Value is not { } value ? NumberOf(part.Number, t) : Floats(t, api) > 0 && Floats(value.Type, api) == 0 ? Spread(value, t) : Cast(value, t);

    /// <summary>A vector with this number in each of its floats.</summary>
    Val Spread(Val number, TypeInfo t)
    {
        number = Cast(number, Type(api.Float));
        var r = Alloc(t);
        for (int i = 0; i < Floats(t, api); i++) Move(FloatOf(r, i), number);
        return r;
    }

    /// <summary>What comes of two values of one type.</summary>
    Val Two(string op, Val a, Val b)
    {
        if (op is "eq" or "ne" or "lt" or "le" or "gt" or "ge") return Compared(op, a, b);
        var t = a.Type;
        int floats = Floats(t, api);
        if (floats > 0)
        {
            var r = Alloc(op == "dot" ? Type(api.Float) : t);
            if (op == "dot") Op(Graph.Op.VDot, r, a, b, floats);
            else if (op is "add" or "sub" or "mul" or "div") Op(op switch { "add" => Graph.Op.VAdd, "sub" => Graph.Op.VSub, "mul" => Graph.Op.VMul, _ => Graph.Op.VDiv }, r, a, b, floats);
            else
                for (int i = 0; i < floats; i++) Move(FloatOf(r, i), Two(op, FloatOf(a, i), FloatOf(b, i)));
            return r;
        }
        return Class(t) switch
        {
            Sc.None or Sc.B => throw NotOf(op, t),
            Sc.F32 or Sc.F64 => FloatMath(op, a, b),
            _ => WholeMath(op, a, b),
        };
    }

    Val FloatMath(string op, Val a, Val b)
    {
        Sc c = Class(a.Type);
        var r = Alloc(a.Type);
        if (Calcs.TryGetValue(op, out var calc)) Op(OpOf("calc", c), r, a, b, (uint)calc);
        else if (op is "add" or "sub" or "mul" or "div" or "min" or "max") Op(OpOf(op, c), r, a, b);
        else throw NotOf(op, a.Type);
        return r;
    }

    Val WholeMath(string op, Val a, Val b)
    {
        var t = a.Type;
        Sc c = Class(t);
        if (op is "atan2" or "pow") return FloatMath(op, Cast(a, Type(api.Double)), Cast(b, Type(api.Double)));
        var (x, y) = (Worked(a), Worked(b));
        var r = Alloc(ScalarType(c));
        if (op is "min" or "max" && IsLargest(t))
        {
            var (first, done) = (Alloc(Type(api.Bool)), new Label());
            Op(Graph.Op.LtI64, first, InOrder(x), InOrder(y));
            Move(r, op == "min" ? x : y);
            Op(Graph.Op.Jt, first, done);
            Move(r, op == "min" ? y : x);
            Bind(done);
        }
        else if (op is "add" or "sub" or "mul" or "div" or "mod" or "min" or "max") Op(OpOf(op, c), r, x, y);
        else throw NotOf(op, t);
        return r with { Type = t };
    }

    Val Compared(string op, Val a, Val b)
    {
        var t = a.Type;
        Sc c = Class(t);
        bool isSame = op is "eq" or "ne";
        var d = Alloc(Type(api.Bool));
        if (isSame && t.Kind == TypeKind.String)
        {
            Op(Graph.Op.EqText, d, a, b);
            if (op == "ne") Op(Graph.Op.NotB, d, d);
            return d;
        }
        if (isSame && Floats(t, api) is > 0 and var floats)
        {
            for (int i = 0; i < floats; i++)
            {
                var one = Compared("eq", FloatOf(a, i), FloatOf(b, i));
                if (i == 0) Move(d, one);
                else Op(Graph.Op.AndB, d, d, one);
            }
            if (op == "ne") Op(Graph.Op.NotB, d, d);
            return d;
        }
        if (c == Sc.None || c == Sc.B && !isSame) throw Error($"a {t.Name} cannot be compared that way");
        (a, b) = (Worked(a), Worked(b));
        if (c == Sc.B)
        {
            Op(Graph.Op.XorB, d, a, b);
            if (op == "eq") Op(Graph.Op.NotB, d, d);
            return d;
        }
        if (op is "gt" or "ge") (a, b, op) = (b, a, op == "gt" ? "lt" : "le");
        if (!isSame && IsLargest(t)) (a, b) = (InOrder(a), InOrder(b));
        Op(OpOf(op, c), d, a, b);
        return d;
    }

    /// <summary>An unsigned number of 64 bits: the one kind that is no smaller than what it is worked with in, and has other
    /// values. It is added, multiplied and compared as it should; divided and turned into a float only up to 2^63 - 1.</summary>
    static bool IsLargest(TypeInfo t) => t.IsWhole && t.Size == 8 && !t.IsSigned;

    /// <summary>An unsigned number of 64 bits moved to where the signed ones begin, so the two are in the same order.</summary>
    Val InOrder(Val v)
    {
        var d = Alloc(ScalarType(Sc.I64));
        Op(Graph.Op.AddI64, d, v, Whole(Sc.I64, long.MinValue));
        return d;
    }

    // ------------------------------------------------------------------ text

    /// <summary>The most digits behind the point the VM writes, and the most texts it joins at once.</summary>
    const int MostDigits = 15, MostJoined = 32;

    /// <summary>A value as text, with so many digits behind the point, or as few as say it.</summary>
    Val TextOf(Val v, int? digits)
    {
        if (v.Type.Kind == TypeKind.String) return v;
        if (v.Type == Module.Unknown) return Broken();
        var d = Alloc(TextType());
        Op(Graph.Op.TextOf, d, m.Image.Sockets.Count + sockets.Count, digits is { } count ? (uint)Math.Clamp(count, 0, MostDigits) : ImageFormat.None);
        sockets.Add(("", v));
        return d;
    }

    TypeInfo TextType() => api.Text.Length > 0 ? Type(api.Text) : throw Error($"the engine has no text");

    /// <summary>Texts one after another.</summary>
    Val Joined(List<Val> texts)
    {
        while (texts.Count > MostJoined) texts = [Joined(texts[..MostJoined]), .. texts[MostJoined..]];
        if (texts.Count == 1) return texts[0];
        var d = Alloc(TextType());
        Op(Graph.Op.Join, [d, texts.Count, .. texts]);
        return d;
    }
}
