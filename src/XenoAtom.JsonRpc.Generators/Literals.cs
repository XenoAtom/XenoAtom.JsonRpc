// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Writes constants in C# and in JSON.
/// </summary>
internal static class Literals
{
    /// <summary>Gets a text in C#, with quotes.</summary>
    public static string ToCode(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

    /// <summary>Gets an integer, in C# and in JSON.</summary>
    public static string ToText(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Gets a number in C# as a <see cref="double"/>.</summary>
    public static string ToCode(double value)
    {
        if (double.IsNaN(value)) return "double.NaN";
        if (double.IsPositiveInfinity(value)) return "double.PositiveInfinity";
        if (double.IsNegativeInfinity(value)) return "double.NegativeInfinity";
        return ToText(value) + "D";
    }

    /// <summary>Gets a text in JSON, with quotes.</summary>
    public static string ToJson(string text)
    {
        var builder = new StringBuilder(text.Length + 2).Append('"');
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\\') builder.Append('\\').Append(c);
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) builder.Append(c).Append(text[++i]);
            else if (c < ' ' || char.IsSurrogate(c)) builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else builder.Append(c);
        }

        return builder.Append('"').ToString();
    }

    /// <summary>
    /// Gets an argument of an attribute in JSON. An enum becomes the name of its value, and a type its name.
    /// </summary>
    public static string ToJson(TypedConstant constant)
    {
        if (constant.IsNull) return "null";
        if (constant.Kind == TypedConstantKind.Array) return "[" + string.Join(",", constant.Values.Select(ToJson)) + "]";
        if (constant.Kind == TypedConstantKind.Enum && constant.Type is INamedTypeSymbol type && FindField(type, constant.Value) is { } field) return ToJson(field.Name);
        return constant.Value switch
        {
            string text => ToJson(text),
            char c => ToJson(c.ToString()),
            ITypeSymbol symbol => ToJson(symbol.ToDisplayString()),
            { } value => ToJson(value) ?? ToJson(Convert.ToString(value, CultureInfo.InvariantCulture)),
            null => "null",
        };
    }

    /// <summary>Checks that a keyword can use names for all its enum values, including those in an array.</summary>
    public static bool HasUnnamedEnum(TypedConstant constant) =>
        !constant.IsNull && (constant.Kind == TypedConstantKind.Array ? constant.Values.Any(HasUnnamedEnum) :
            constant.Kind == TypedConstantKind.Enum && constant.Type is INamedTypeSymbol type && FindField(type, constant.Value) is null);

    /// <summary>
    /// Gets the default value of a parameter, which can have any type that a contract allows.
    /// </summary>
    public static DefaultValue GetDefault(IParameterSymbol parameter, TypeReference type)
    {
        // The compiler gives null for null and for the default value of a struct.
        if (parameter.ExplicitDefaultValue is not { } value) return type.CanBeNull ? new DefaultValue("null", "null") : new DefaultValue("default", GetDefaultJson(type));

        if (type.Shape == TypeShape.Enum)
        {
            var symbol = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : parameter.Type;
            var number = Convert.ToString(value, CultureInfo.InvariantCulture);
            return new DefaultValue($"({type.Code})({number})", symbol is INamedTypeSymbol named ? GetEnumJson(named, value) : number);
        }

        var code = value switch
        {
            string text => ToCode(text),
            bool boolean => boolean ? "true" : "false",
            float.NaN => "float.NaN",
            float.PositiveInfinity => "float.PositiveInfinity",
            float.NegativeInfinity => "float.NegativeInfinity",
            float number => ToText(number) + "F",
            double number => ToCode(number),
            decimal number => number.ToString(CultureInfo.InvariantCulture) + "M",
            uint number => number.ToString(CultureInfo.InvariantCulture) + "U",
            long number => number.ToString(CultureInfo.InvariantCulture) + "L",
            ulong number => number.ToString(CultureInfo.InvariantCulture) + "UL",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
        return new DefaultValue(code, value is string s ? ToJson(s) : ToJson(value));
    }

    /// <summary>
    /// Gets the value of an enum as the library writes it: its name, the names of its flags, or the number 0 for no flag at all. Null when the enum does not have the value.
    /// </summary>
    private static string? GetEnumJson(INamedTypeSymbol type, object value)
    {
        if (FindField(type, value) is { } field) return ToJson(Attributes.GetEnumJsonName(field));
        if (!type.GetAttributes().Any(static attribute => Attributes.Is(attribute.AttributeClass, "System", "FlagsAttribute"))) return null;
        var rest = ToBits(value);
        if (rest == 0) return "0";

        // Those with the highest value first, because they can combine others
        var names = new List<string>();
        foreach (var flag in type.GetMembers().OfType<IFieldSymbol>().Where(static field => field.HasConstantValue).OrderByDescending(static field => ToBits(field.ConstantValue!)))
        {
            var bits = ToBits(flag.ConstantValue!);
            if ((bits & rest) == 0 || (bits & ~ToBits(value)) != 0) continue;
            rest &= ~bits;
            names.Insert(0, Attributes.GetEnumJsonName(flag));
        }

        return rest == 0 ? ToJson(string.Join(", ", names)) : null;
    }

    /// <summary>
    /// Gets the bits of a value of an enum.
    /// </summary>
    public static ulong ToBits(object value) => value is ulong number ? number : unchecked((ulong)Convert.ToInt64(value, CultureInfo.InvariantCulture));

    /// <summary>
    /// Gets the field of an enum with a value.
    /// </summary>
    private static IFieldSymbol? FindField(INamedTypeSymbol type, object? value) =>
        type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field => field.HasConstantValue && Equals(field.ConstantValue, value));

    /// <summary>
    /// Gets a boolean or a number in JSON, or null when JSON has no text for it.
    /// </summary>
    private static string? ToJson(object value) => value switch
    {
        bool boolean => boolean ? "true" : "false",
        float number => float.IsNaN(number) || float.IsInfinity(number) ? null : ToText(number),
        double number => double.IsNaN(number) || double.IsInfinity(number) ? null : ToText(number),
        byte or sbyte or short or ushort or int or uint or long or ulong or decimal => Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>
    /// Gets a constant in JSON after its conversion to the type of its property: <c>double Size = 5</c> has an <see cref="int"/> in the source.
    /// </summary>
    /// <returns>The JSON, or null when JSON has no text for the value, or when the type cannot have it, which the compiler reports.</returns>
    public static string? ToJson(object value, TypeShape shape)
    {
        try
        {
            object? converted = shape switch
            {
                TypeShape.Boolean => value as bool?,
                TypeShape.Byte => Convert.ToByte(value, CultureInfo.InvariantCulture),
                TypeShape.SByte => Convert.ToSByte(value, CultureInfo.InvariantCulture),
                TypeShape.Int16 => Convert.ToInt16(value, CultureInfo.InvariantCulture),
                TypeShape.UInt16 => Convert.ToUInt16(value, CultureInfo.InvariantCulture),
                TypeShape.Int32 => Convert.ToInt32(value, CultureInfo.InvariantCulture),
                TypeShape.UInt32 => Convert.ToUInt32(value, CultureInfo.InvariantCulture),
                TypeShape.Int64 => Convert.ToInt64(value, CultureInfo.InvariantCulture),
                TypeShape.UInt64 => Convert.ToUInt64(value, CultureInfo.InvariantCulture),
                TypeShape.Single => Convert.ToSingle(value is char c ? (int)c : value, CultureInfo.InvariantCulture),
                TypeShape.Double => Convert.ToDouble(value is char c ? (int)c : value, CultureInfo.InvariantCulture),
                TypeShape.Decimal => Convert.ToDecimal(value is char c ? (int)c : value, CultureInfo.InvariantCulture),
                _ => null,
            };
            return shape == TypeShape.String ? value is string text ? ToJson(text) : null : converted is null ? null : ToJson(converted);
        }
        catch (Exception exception) when (exception is InvalidCastException or OverflowException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Gets the default value of a type in JSON, or null for a reference type, which has none.</summary>
    private static string? GetDefaultJson(TypeReference type) => type.Shape switch
    {
        TypeShape.Boolean => "false",
        <= TypeShape.Decimal => "0",
        TypeShape.Guid => "\"00000000-0000-0000-0000-000000000000\"",
        TypeShape.DateTime => "\"0001-01-01T00:00:00\"",
        TypeShape.DateTimeOffset => "\"0001-01-01T00:00:00+00:00\"",
        TypeShape.TimeSpan => "\"00:00:00\"",
        TypeShape.ByteMemory => "\"\"",
        TypeShape.List when type.IsValueType => "[]",
        _ => null,
    };

    // The generator also runs on .NET Framework (in Visual Studio), where "R" can lose the last digit, and the sign of -0.
    public static string ToText(double value)
    {
        if (value == 0) return 1 / value < 0 ? "-0" : "0";
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed == value ? text : value.ToString("G17", CultureInfo.InvariantCulture);
    }

    private static string ToText(float value)
    {
        if (value == 0) return 1 / value < 0 ? "-0" : "0";
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && parsed == value ? text : value.ToString("G9", CultureInfo.InvariantCulture);
    }
}
