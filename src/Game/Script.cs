namespace FFSTrainer.Game;

/// <summary>Building blocks of Blueprint bytecode (opcodes of EExprToken).</summary>
public static class Op
{
    public const byte LocalVariable = 0x00, InstanceVariable = 0x01, Jump = 0x06, JumpIfNot = 0x07, Nothing = 0x0B, Let = 0x0F,
        EndParms = 0x16, Self = 0x17, Context = 0x19, FinalFunction = 0x1C, Return = 0x04, LetBool = 0x14, ByteConst = 0x24, True = 0x27, False = 0x28, NoObject = 0x2A, DynamicCast = 0x2E, PrimitiveCast = 0x38, ObjectToBool = 0x01, VirtualFunction = 0x1B, IntConst = 0x1D, ObjectConst = 0x20, DoubleConst = 0x37,
        LocalVirtualFunction = 0x45, LetObj = 0x5F, PopFlow = 0x4D, PopFlowIfNot = 0x4F, CallMath = 0x68;

    public static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    public static byte[] P(ulong pointer) => BitConverter.GetBytes(pointer);
    public static byte[] Local(ulong property) => Cat([LocalVariable], P(property));
    public static byte[] Instance(ulong property) => Cat([InstanceVariable], P(property));
    public static byte[] Int(int value) => Cat([IntConst], BitConverter.GetBytes(value));
    public static byte[] Double(double value) => Cat([DoubleConst], BitConverter.GetBytes(value));
    public static byte[] Object(ulong value) => Cat([ObjectConst], P(value));
    public static byte[] Math(ulong function, params byte[][] args) => Cat([CallMath], P(function), Cat(args), [EndParms]);
    public static byte[] Assign(ulong property, byte[] target, byte[] value) => Cat([Let], P(property), target, value);
    public static byte[] Byte(byte value) => [ByteConst, value];
    public static byte[] Call(uint name, params byte[][] args) =>
        Cat([LocalVirtualFunction], BitConverter.GetBytes(name), new byte[8], Cat(args), [EndParms]);
    public static byte[] CallNative(ulong function, params byte[][] args) => Cat([FinalFunction], P(function), Cat(args), [EndParms]);
    /// <summary>True when an object exists and is of a class, or of one derived from it.</summary>
    public static byte[] Is(byte[] value, ulong type) => Cat([PrimitiveCast, ObjectToBool, DynamicCast], P(type), value);
    public static byte[] GoTo(int offset) => Cat([Jump], BitConverter.GetBytes(offset));
    public static byte[] GoToIfNot(int offset, byte[] condition) => Cat([JumpIfNot], BitConverter.GetBytes(offset), condition);
    public static byte[] InContext(byte[] target, ulong resultProperty, byte[] expression) =>
        Cat([Context], target, BitConverter.GetBytes(expression.Length), P(resultProperty), expression);

    /// <summary>Fills the rest of a site: a jump to its end when there is room, otherwise empty statements.</summary>
    public static byte[] Fill(byte[] code, int offset, int length)
    {
        if (code.Length > length) throw new InvalidOperationException($"Code trop long ({code.Length} > {length}).");
        var tail = code.Length + 5 <= length ? GoTo(offset + length) : [];
        return Cat(code, tail, Enumerable.Repeat(Nothing, length - code.Length - tail.Length).ToArray());
    }
}

/// <summary>
/// Expected shape of original bytecode. Tokens: hex bytes, P (8 bytes), N (12 bytes), U (4 bytes), ? (1 byte),
/// i:value (int32), d:value (double).
/// </summary>
public static class Pattern
{
    public static bool Matches(ReadOnlySpan<byte> code, string pattern)
    {
        var at = 0;
        foreach (var token in pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (token)
            {
                case "P": at += 8; continue;
                case "N": at += 12; continue;
                case "U": at += 4; continue;
                case "?": at += 1; continue;
            }
            byte[] expected = token[..2] switch
            {
                "i:" => BitConverter.GetBytes(int.Parse(token[2..])),
                "d:" => BitConverter.GetBytes(double.Parse(token[2..], System.Globalization.CultureInfo.InvariantCulture)),
                _ => Convert.FromHexString(token),
            };
            if (at + expected.Length > code.Length || !code.Slice(at, expected.Length).SequenceEqual(expected)) return false;
            at += expected.Length;
        }
        return at == code.Length;
    }
}
