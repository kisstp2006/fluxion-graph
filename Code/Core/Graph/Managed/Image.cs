// SPDX-License-Identifier: MIT OR Apache-2.0
// The image format, as fluxion_graph.h lays it out: what the compiler
// writes and the VM loads.
using System.Runtime.InteropServices;

namespace Fluxion.Graph;

/// <summary>The VM's instructions, in fluxion_graph.h's order.</summary>
public enum Op : uint
{
    Nop, Mov4, Mov8, MovN, In, Out, Self, Jmp, Jt, Jf, Call, CallG, Emit, Ret, Wait, Mark,
    AddI32, SubI32, MulI32, DivI32, ModI32, MinI32, MaxI32, NegI32, EqI32, NeI32, LtI32, LeI32,
    AddI64, SubI64, MulI64, DivI64, ModI64, MinI64, MaxI64, NegI64, EqI64, NeI64, LtI64, LeI64,
    AddF32, SubF32, MulF32, DivF32, MinF32, MaxF32, NegF32, EqF32, NeF32, LtF32, LeF32, AbsF32, SqrtF32, FloorF32, CeilF32,
    AddF64, SubF64, MulF64, DivF64, MinF64, MaxF64, NegF64, EqF64, NeF64, LtF64, LeF64, AbsF64, SqrtF64, FloorF64, CeilF64,
    NotB, AndB, OrB, XorB,
    I32ToI64, I32ToF32, I32ToF64, I64ToI32, I64ToF32, I64ToF64, F32ToI32, F32ToI64, F32ToF64, F64ToI32, F64ToI64, F64ToF32, BToI32, I32ToB,
    VAdd, VSub, VMul, VDiv, VScale, VDot, VNeg, VLen,
    Text, InText, OutText, Await, Hear,
    GetF, SetF, HasC, AddC, DropC,
    Now, Rand, There, EqText, TextOf, Join, CalcF32, CalcF64, Say,
    Count,
}

/// <summary>What <see cref="Op.CalcF32"/> and <see cref="Op.CalcF64"/> work out, in fluxion_graph.h's order. Angles are in
/// radians.</summary>
public enum Calc : uint { Sin, Cos, Tan, Asin, Acos, Atan, Atan2, Exp, Log, Pow, Mod, Round }

public enum ImportKind : uint { Function, Event, Field, Component }

/// <summary>What an error the VM raises carries as its code.</summary>
public enum GraphError { Divide = 1, Budget = 2, Instance = 3, OutOfMemory = 4, Stack = 5, Failed = 6, Component = 7 }

/// <summary>What a mark tells.</summary>
public enum MarkKind : uint
{
    /// <summary>The node begins, and what it is given is ready: its inputs.</summary>
    Ran,
    /// <summary>What the node gives is in its place: its outputs.</summary>
    Seen,
    /// <summary>The run goes along a wire.</summary>
    Took,
}

public static class ImageFormat
{
    public const uint Magic = 0x42475846;
    public const uint Version = 3;
    /// <summary>In the header's flags: the image has marks, so what runs on it can be watched.</summary>
    public const uint HasMarks = 1;
    public const uint None = uint.MaxValue;
    public const uint FunctionHandler = 1;
    /// <summary>In a function's flags: its author offers it to others, to be called when something happens to them.</summary>
    public const uint FunctionConnectable = 4;
    public const uint VariableExported = 1;
    /// <summary>In a variable's flags: the compiler's own, for what a node keeps between calls, and nobody's to show.</summary>
    public const uint VariableHidden = 2;
}

[StructLayout(LayoutKind.Sequential)] public struct ImageName { public uint Offset, Length; }
[StructLayout(LayoutKind.Sequential)] public struct ImageSection { public uint Offset, Count; }

[StructLayout(LayoutKind.Sequential)]
public struct ImageHeader
{
    public uint Magic, Format, Size, Flags, InstanceSize, InstanceAlign;
    public ImageSection Strings, Imports, Functions, Slots, Variables, Constants, Code, Lines, Sockets, Messages;
}

[StructLayout(LayoutKind.Sequential)]
public struct ImageImport
{
    public ImportKind Kind;
    public ImageName Name, Signature;
}

[StructLayout(LayoutKind.Sequential)]
public struct ImageFunction
{
    public ImageName Name, Signature;
    public uint Flags, Event, Code, CodeSize, FrameSize, Constants, ConstantsSize, Params, ParamCount, ResultSize;
}

/// <summary>A parameter of a function, or of a message: that one has no place in a frame, and offset 0.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ImageSlot
{
    public uint Offset, Size;
    /// <summary>What its author calls it, or empty.</summary>
    public ImageName Name;
    /// <summary>What it is where a caller is given nothing for it: where in the constants, its text as a variable's;
    /// <see cref="ImageFormat.None"/> for zero.</summary>
    public uint Initial;
}

/// <summary>What a graph says to who listens. Its signature names its parameters' types and no result: "float:".</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ImageMessage
{
    public ImageName Name, Signature;
    public uint Params, ParamCount;
}

[StructLayout(LayoutKind.Sequential)]
public struct ImageVariable
{
    public ImageName Name, Type;
    public uint Offset, Size, Initial, Flags;
}

[StructLayout(LayoutKind.Sequential)] public struct ImageLine { public uint Function, Pc, Node; }

/// <summary>An input or an output of a node, as a mark shows it: where it is in the frame.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct ImageSocket
{
    public ImageName Pin, Type;
    public uint Offset;
}
