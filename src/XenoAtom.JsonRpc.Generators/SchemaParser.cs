// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Reads a class with a <c>[JsonRpcSchema]</c>, or with an attribute that derives from it.
/// </summary>
/// <remarks>
/// <see cref="TypeChecker"/> finds what JSON cannot have. This class finds what a schema needs beyond that: a description and a default value of each member, limits, and types that a person can edit as text.
/// Comments and initial values are only in the source, so all types must be in the project.
/// </remarks>
internal sealed class SchemaParser
{
    /// <summary>How many objects, dictionaries and lists can be inside of each other, with the record itself.</summary>
    private const int MaxLevels = 6;

    /// <summary>The size of a document, so that it fits into a message of 64 KiB, also as a text with escapes.</summary>
    private const int MaxBytes = 32 * 1024;

    private const string DataAnnotations = "System.ComponentModel.DataAnnotations";

    private readonly INamedTypeSymbol _record;
    private readonly AttributeData _attribute;
    private readonly Compilation _compilation;
    private readonly CancellationToken _cancellationToken;
    private readonly DiagnosticBag _diagnostics = new();
    private readonly TypeChecker _types;
    private readonly string _name;

    private SchemaParser(INamedTypeSymbol record, AttributeData attribute, Compilation compilation, CancellationToken cancellationToken)
    {
        _record = record;
        _attribute = attribute;
        _compilation = compilation;
        _cancellationToken = cancellationToken;
        _name = _diagnostics.ReadArgument(attribute, "name", record) as string ?? "";
        _types = new TypeChecker(compilation, _name, maxAttachments: 0, _diagnostics, cancellationToken) { IsSchema = true };
    }

    /// <summary>
    /// Reads the class of a declaration.
    /// </summary>
    /// <returns>The schema or its errors, or null when this declaration has no attribute of a schema.</returns>
    public static SchemaResult? Parse(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        if (context.SemanticModel.GetDeclaredSymbol(context.Node, cancellationToken) is not INamedTypeSymbol record) return null;
        var attributes = Attributes.FindAt(context.Node, record, "JsonRpcSchemaAttribute");
        if (attributes.Length == 0) return null;
        var parser = new SchemaParser(record, attributes[0], context.SemanticModel.Compilation, cancellationToken);
        if (attributes.Length > 1) parser.ReportRecord("it has more than one attribute that gives it a schema");
        return parser.Parse();
    }

    private SchemaResult Parse()
    {
        if (_diagnostics.Count == 0 && !Names.IsWireName(_name)) _diagnostics.Report(Diagnostics.InvalidName, Attributes.GetLocation(_attribute), _name, "schema");
        if (_record.IsGenericType)
        {
            ReportRecord("it cannot be generic, or be inside of a generic type");
            return new SchemaResult(null, _diagnostics.ToArray());
        }

        _types.Check(_record.WithNullableAnnotation(NullableAnnotation.NotAnnotated), _record);
        var root = ParseObject(_record, _record, level: 1);
        new ContextChecker(_compilation, "schema", _name, _attribute, _diagnostics).Check([_record], _types.HasEnumWithoutConverter);
        if (_diagnostics.Count > 0 || root is null) return new SchemaResult(null, _diagnostics.ToArray());

        var json = SchemaWriter.Write(_name, root);
        var size = Encoding.UTF8.GetByteCount(json);
        if (size > MaxBytes)
        {
            ReportRecord($"its schema has {Literals.ToText(size)} bytes, and {Literals.ToText(MaxBytes)} are possible. Split it into several records");
            return new SchemaResult(null, _diagnostics.ToArray());
        }

        return new SchemaResult(new SchemaModel(TypeChecker.GetCode(_record), _name, json), default);
    }

    private void ReportRecord(string reason) => _diagnostics.Report(Diagnostics.InvalidSchema, _record, _record.Name, reason);

    private void ReportType(ISymbol owner, ITypeSymbol type, string reason) => _diagnostics.Report(Diagnostics.UnsupportedSchemaType, owner, type.ToDisplayString(), reason);

    private void ReportDefault(IPropertySymbol property, string reason) => _diagnostics.Report(Diagnostics.InvalidDefault, property, property.Name, reason);

    private void ReportLimit(AttributeData attribute, ISymbol owner, string reason) =>
        _diagnostics.Report(Diagnostics.InvalidLimit, Attributes.GetLocation(attribute) ?? owner.Locations.FirstOrDefault(static location => location.IsInSource), GetShortName(attribute), owner.Name, reason);

    private static string GetShortName(AttributeData attribute)
    {
        const string suffix = "Attribute";
        var name = attribute.AttributeClass?.Name ?? "";
        return name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
    }

    private bool IsInProject(ITypeSymbol type) => SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, _compilation.Assembly);

    /// <summary>
    /// Reads the record, or one that is a value of a dictionary.
    /// </summary>
    /// <param name="type">The type.</param>
    /// <param name="owner">What uses it, for errors of a type that has no place in the project.</param>
    /// <param name="level">How many objects, dictionaries and lists there are down to this one.</param>
    private SchemaNode? ParseObject(INamedTypeSymbol type, ISymbol owner, int level)
    {
        // Without a definition it has an error already
        if (_types.Find(type) is not { } definition) return null;
        if (definition.Discriminator is not null)
        {
            ReportType(owner, type, "derived types are not possible");
            return null;
        }

        for (INamedTypeSymbol? current = type; current is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; current = current.BaseType)
        {
            if (!IsInProject(current))
            {
                ReportType(owner, current, "it must be in this project, because its comments and initial values are only in the source");
                return null;
            }

            foreach (var constructor in current.InstanceConstructors)
            {
                // A primary constructor has the syntax of its type
                if (constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) is ConstructorDeclarationSyntax)
                    ReportType(constructor, current, "it cannot have a constructor with a body, because the generator does not run it and would not see what it sets");
            }
        }

        if (definition.Documentation.Length == 0) ReportDescription(type, type.Name);
        var node = new SchemaNode(TypeShape.Object) { Description = definition.Documentation };
        ReadAttributes(node, type, type.GetAttributes());
        var properties = TypeChecker.GetProperties(TypeChecker.GetAllProperties(type));
        foreach (var model in definition.Properties)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var property = properties.First(property => property.Name == model.Name);
            if (ParseProperty(property, model, level) is { } value) node.Members.Add(new SchemaMember(model.JsonName, value, model.IsRequired));
        }

        return node;
    }

    private void ReportDescription(ISymbol symbol, string name) => _diagnostics.Report(Diagnostics.MissingDescription, symbol, name, _name);

    private SchemaNode? ParseProperty(IPropertySymbol property, PropertyModel model, int level)
    {
        // The errors of its type can be in another project
        _diagnostics.Fallback = property.Locations.FirstOrDefault(static location => location.IsInSource);
        if (model.Documentation.Length == 0) ReportDescription(property, property.Name);
        if (ParseType(property.Type, model.Type, property, model.Documentation, level) is not { } node) return null;

        // [Range(1, 5)] int Size of a positional record is an attribute of the parameter
        var parameter = property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) is ParameterSyntax
            ? property.ContainingType.InstanceConstructors.SelectMany(static constructor => constructor.Parameters).FirstOrDefault(parameter => parameter.Name == property.Name && parameter.Locations.Any(location => property.Locations.Contains(location)))
            : null;
        ReadAttributes(node, property, parameter is null ? property.GetAttributes() : [.. property.GetAttributes(), .. parameter.GetAttributes()]);
        if (model.IsRequired)
        {
            if (level == 1) ReportDefault(property, $"it is required, but '{_record.Name}' must have a value when nothing is set");
        }
        else if (GetDefault(property, parameter is null ? null : model.DefaultJson, node, out var problem) is { } json)
        {
            node.DefaultJson = json;
        }
        else
        {
            ReportDefault(property, problem);
        }

        return node;
    }

    private SchemaNode? ParseType(ITypeSymbol type, TypeReference reference, IPropertySymbol property, string description, int level)
    {
        switch (reference.Shape)
        {
            case <= TypeShape.String:
                return new SchemaNode(reference.Shape) { CanBeNull = reference.CanBeNull, Description = description };

            case TypeShape.Enum:
                return ParseEnum(type, reference, property, description);

            case TypeShape.List or TypeShape.Dictionary:
                if (reference.CanBeNull) return Fail("a list or a dictionary cannot be null, use [] when it is empty");
                var isList = reference.Shape == TypeShape.List;
                var last = isList ? level + 1 : level + 2; // The dictionary and its records
                if (last > MaxLevels) return Fail($"it reaches the level {Literals.ToText(last)}, and only {Literals.ToText(MaxLevels)} objects, dictionaries and lists can be inside of each other");
                var element = reference.Element!;
                if (isList ? element.Shape is not (<= TypeShape.String or TypeShape.Enum) : element.Shape != TypeShape.Object)
                    return Fail(isList ? "the values of a list must be bool, numbers, texts or values of an enum. For records, use a Dictionary<string, T> with a key that keeps its meaning" : "the values of a dictionary must be records");
                if (element.CanBeNull) return Fail("the values of a list or a dictionary cannot be null");

                var elementType = type is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)type).TypeArguments.Last();
                var value = isList ? ParseType(elementType, element, property, "", last) : ParseObject((INamedTypeSymbol)elementType, property, last);
                return value is null ? null : new SchemaNode(reference.Shape) { Description = description, Element = value };

            case TypeShape.Object:
                return Fail("a record inside of another one is only possible as a value of a Dictionary<string, T>");

            default:
                return Fail("use bool, a number, string or an enum");
        }

        SchemaNode? Fail(string reason)
        {
            ReportType(property, type, reason);
            return null;
        }
    }

    private SchemaNode? ParseEnum(ITypeSymbol type, TypeReference reference, IPropertySymbol property, string description)
    {
        var symbol = GetValueType(type);
        if (_types.Find(symbol) is not { } definition) return null;
        if (definition.IsFlags)
        {
            ReportType(property, symbol, "an enum with [Flags] is not possible, use a list of an enum without it");
            return null;
        }

        if (!IsInProject(symbol))
        {
            ReportType(property, symbol, "it must be in this project, because its comments are only in the source");
            return null;
        }

        foreach (var value in definition.Values.Where(static value => value.Documentation.Length == 0))
            ReportDescription(symbol.GetMembers(value.Name).FirstOrDefault() ?? symbol, $"{symbol.Name}.{value.Name}");
        return new SchemaNode(TypeShape.Enum) { CanBeNull = reference.CanBeNull, Description = description, Values = definition.Values };
    }

    /// <summary>Gets the type inside of a <c>Nullable&lt;T&gt;</c>, or the type itself.</summary>
    private static ITypeSymbol GetValueType(ITypeSymbol type) => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

    // ------------------------------------------------------------------------------------------------------------------
    // Default values

    /// <summary>
    /// Gets the default value of a member in JSON.
    /// </summary>
    /// <param name="property">The property.</param>
    /// <param name="parameterJson">The default value of its parameter in a positional record, or null.</param>
    /// <param name="node">Its schema, with its limits.</param>
    /// <param name="problem">Why there is none, when the result is null.</param>
    private string? GetDefault(IPropertySymbol property, string? parameterJson, SchemaNode node, out string problem)
    {
        const string noConstant = "its initial value must be a constant, null where the type allows it, or [] for an empty list or dictionary";
        problem = "";
        var type = GetValueType(property.Type);
        object? value;
        if (parameterJson is not null)
        {
            // Of the compiler: a constant in any case
            value = property.ContainingType.InstanceConstructors.SelectMany(static constructor => constructor.Parameters).First(parameter => parameter.Name == property.Name && parameter.HasExplicitDefaultValue).ExplicitDefaultValue;
            if (value is null && parameterJson != "null") return CheckLimits(property, node, parameterJson, null, out problem);
        }
        else if (GetInitialValue(property) is { } expression)
        {
            if (expression is CollectionExpressionSyntax { Elements.Count: 0 } && node.Element is not null) return node.Shape == TypeShape.List ? "[]" : "{}";
            var constant = _compilation.GetSemanticModel(expression.SyntaxTree).GetConstantValue(expression, _cancellationToken);
            if (!constant.HasValue)
            {
                problem = noConstant;
                return null;
            }

            value = constant.Value;
        }
        else
        {
            // Without an initial value: null, 0 or false
            if (!node.CanBeNull && type.IsReferenceType)
            {
                problem = node.Element is null ? "without an initial value it is null, which its type does not allow" : "without an initial value it is null, use [] for an empty one";
                return null;
            }

            value = node.CanBeNull ? null : 0;
            if (value is not null && node.Shape == TypeShape.Boolean) value = false;
        }

        if (value is null)
        {
            if (node.CanBeNull) return "null";
            problem = "it is null, which its type does not allow";
            return null;
        }

        string? json;
        if (node.Shape == TypeShape.Enum)
        {
            json = FindEnumValue((INamedTypeSymbol)type, value);
            if (json is null) problem = $"the enum '{type.Name}' has no value {Convert.ToString(value, CultureInfo.InvariantCulture)}";
        }
        else
        {
            json = Literals.ToJson(value, node.Shape);
            if (json is null) problem = node.Element is null ? "JSON has no text for it" : noConstant;
        }

        return json is null ? null : CheckLimits(property, node, json, value as string, out problem);
    }

    /// <summary>Gets the JSON name of a value of an enum, also when the constant has another type, such as 0.</summary>
    private static string? FindEnumValue(INamedTypeSymbol type, object value)
    {
        if (value is not (byte or sbyte or short or ushort or int or uint or long or ulong)) return null;
        var bits = Literals.ToBits(value);
        var field = type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field => field.HasConstantValue && Literals.ToBits(field.ConstantValue!) == bits);
        return field is null ? null : Literals.ToJson(Attributes.GetEnumJsonName(field));
    }

    private ExpressionSyntax? GetInitialValue(IPropertySymbol property)
    {
        foreach (var reference in property.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(_cancellationToken) is not PropertyDeclarationSyntax { Initializer.Value: var value }) continue;
            while (value is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppression) value = suppression.Operand;
            return value;
        }

        return null;
    }

    private static string? CheckLimits(IPropertySymbol property, SchemaNode node, string json, string? text, out string problem)
    {
        problem = "";
        if (node.Minimum is { } minimum && Compare(json, minimum, node.Shape) < 0) problem = $"{json} is below the minimum {minimum}";
        else if (node.Maximum is { } maximum && Compare(json, maximum, node.Shape) > 0) problem = $"{json} is above the maximum {maximum}";
        else if (text is not null && node.MinLength is { } minLength && GetLength(text) < minLength) problem = $"the text is shorter than {Literals.ToText(minLength)}";
        else if (text is not null && node.MaxLength is { } maxLength && GetLength(text) > maxLength) problem = $"the text is longer than {Literals.ToText(maxLength)}";
        return problem.Length == 0 ? json : null;
    }

    /// <summary>Gets the number of Unicode characters, as JSON Schema counts them. A character outside of the first 65,536 is one, and not two as in C#.</summary>
    private static int GetLength(string text)
    {
        var length = text.Length;
        for (var i = 1; i < text.Length; i++)
        {
            if (!char.IsSurrogatePair(text[i - 1], text[i])) continue;
            length--;
            i++;
        }

        return length;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Limits and keywords

    /// <summary>
    /// Reads the attributes of a property, or of the record itself.
    /// </summary>
    private void ReadAttributes(SchemaNode node, ISymbol owner, IEnumerable<AttributeData> attributes)
    {
        // A limit of a list counts for each of its values
        var value = node.Shape == TypeShape.List ? node.Element! : node;
        foreach (var attribute in attributes)
        {
            // The compiler reports an attribute without a constructor
            if (attribute.AttributeConstructor is null) continue;
            var type = attribute.AttributeClass;
            if (Attributes.Is(type, Attributes.Library, "MaxCountAttribute")) ReadMaxCount(attribute, owner, node);
            else if (Attributes.Is(type, DataAnnotations, "RangeAttribute")) ReadRange(attribute, owner, value);
            else if (Attributes.Is(type, DataAnnotations, "StringLengthAttribute")) ReadStringLength(attribute, owner, value);
            else if (Attributes.IsOrDerivesFrom(type, DataAnnotations, "ValidationAttribute")) ReportLimit(attribute, owner, "of the attributes for validation, only [Range], [StringLength] and [MaxCount] have a place in the schema");
            ReadKeywords(attribute, owner, node, value);
        }
    }

    private void ReadMaxCount(AttributeData attribute, ISymbol owner, SchemaNode node)
    {
        if (Attributes.GetArgument(attribute, 0) is not int count) return;
        if (node.Element is null) ReportLimit(attribute, owner, "it is only for a list or a dictionary");
        else if (count < 1) ReportLimit(attribute, owner, "the number must be 1 or higher");
        else node.MaxCount = count;
    }

    private void ReadStringLength(AttributeData attribute, ISymbol owner, SchemaNode node)
    {
        if (Attributes.GetArgument(attribute, 0) is not int maximum) return;
        var minimum = Attributes.GetProperty(attribute, "MinimumLength") as int? ?? 0;
        if (node.Shape != TypeShape.String) ReportLimit(attribute, owner, "it is only for a text or a list of texts");
        else if (minimum < 0 || maximum < minimum) ReportLimit(attribute, owner, "the lengths must be 0 or higher, and the minimum cannot be above the maximum");
        else
        {
            node.MaxLength = maximum;
            if (minimum > 0) node.MinLength = minimum;
        }
    }

    private void ReadRange(AttributeData attribute, ISymbol owner, SchemaNode node)
    {
        // [Range(typeof(decimal), "0", "1")] parses its texts in the culture of the computer, and needs reflection
        if (attribute.ConstructorArguments.Length != 2)
        {
            ReportLimit(attribute, owner, "use the constructor with two numbers");
            return;
        }

        if (node.Shape > TypeShape.Decimal || node.Shape == TypeShape.Boolean)
        {
            ReportLimit(attribute, owner, "it is only for a number or a list of numbers");
            return;
        }

        if (Attributes.GetProperty(attribute, "MinimumIsExclusive") is true || Attributes.GetProperty(attribute, "MaximumIsExclusive") is true)
        {
            ReportLimit(attribute, owner, "the limits are always possible values");
            return;
        }

        if (Attributes.GetArgument(attribute, 0) is not { } first || Attributes.GetArgument(attribute, 1) is not { } second) return;
        if (!TryGetLimit(first, node.Shape, double.NegativeInfinity, out var minimum) || !TryGetLimit(second, node.Shape, double.PositiveInfinity, out var maximum))
        {
            ReportLimit(attribute, owner, "the type of the property cannot have both limits. Use an infinite double when there is no limit");
            return;
        }

        if (minimum is not null && maximum is not null && Compare(minimum, maximum, node.Shape) > 0)
        {
            ReportLimit(attribute, owner, "the minimum cannot be above the maximum");
            return;
        }

        node.Minimum = minimum;
        node.Maximum = maximum;
    }

    /// <summary>
    /// Gets a limit in JSON.
    /// </summary>
    /// <param name="value">An <see cref="int"/> or a <see cref="double"/>.</param>
    /// <param name="shape">The type of the property.</param>
    /// <param name="none">The infinite value that means no limit.</param>
    /// <param name="json">The limit, or null when there is none.</param>
    /// <returns>Whether the type can have the value.</returns>
    private static bool TryGetLimit(object value, TypeShape shape, double none, out string? json)
    {
        const double maxInteger = 9007199254740992; // 2^53: a double does not have each integer above it

        json = null;
        if (value is double number)
        {
            if (number.Equals(none)) return true;
            if (double.IsNaN(number) || double.IsInfinity(number)) return false;
            if (shape < TypeShape.Single)
            {
                if (Math.Floor(number) != number || Math.Abs(number) > maxInteger) return false;
                value = (long)number;
            }
        }

        json = Literals.ToJson(value, shape);
        return json is not null;
    }

    /// <summary>Compares two numbers in JSON that the type can have.</summary>
    private static int Compare(string first, string second, TypeShape shape) => shape is TypeShape.Single or TypeShape.Double
        ? double.Parse(first, NumberStyles.Float, CultureInfo.InvariantCulture).CompareTo(double.Parse(second, NumberStyles.Float, CultureInfo.InvariantCulture))
        : decimal.Parse(first, NumberStyles.Float, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(second, NumberStyles.Float, CultureInfo.InvariantCulture));

    /// <summary>Reads the parameters and properties of an attribute with a <c>[JsonRpcSchemaKeyword]</c>.</summary>
    private void ReadKeywords(AttributeData attribute, ISymbol owner, SchemaNode node, SchemaNode value)
    {
        var keywords = new List<(string Key, SchemaNode Node, string Json)>();
        var parameters = attribute.AttributeConstructor!.Parameters;
        for (var i = 0; i < parameters.Length && i < attribute.ConstructorArguments.Length; i++) Read(parameters[i], attribute.ConstructorArguments[i]);
        foreach (var argument in attribute.NamedArguments)
        {
            for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
            {
                if (type.GetMembers(argument.Key).FirstOrDefault() is not { } member) continue;
                Read(member, argument.Value);
                break;
            }
        }

        foreach (var (key, target, json) in keywords)
        {
            if (target.Keywords.Any(item => item.Key == key)) ReportLimit(attribute, owner, $"another attribute has the keyword '{key}' too");
            else if (json is not ("null" or "false")) target.Keywords.Add((key, json));
        }

        void Read(ISymbol member, TypedConstant constant)
        {
            if (constant.Kind == TypedConstantKind.Error || member.GetAttributes().FirstOrDefault(static item => Attributes.Is(item.AttributeClass, Attributes.Library, "JsonRpcSchemaKeywordAttribute")) is not { } keyword) return;
            var key = Attributes.GetArgument(keyword, 0) as string;
            if (!IsKeyword(key))
            {
                ReportLimit(attribute, owner, $"'{key}' cannot be a keyword: it begins with 'x-', then has the characters a-z, 0-9 and '-', and is not '{SchemaWriter.EnumDescriptions}'");
                return;
            }

            // The values of JsonRpcSchemaTarget
            var target = Attributes.GetProperty(keyword, "Target") as int? ?? 0;
            if (target == 1 && value.Shape != TypeShape.String) ReportLimit(attribute, owner, "it is only for a text or a list of texts");
            else if (target == 2 && node.Shape != TypeShape.Dictionary) ReportLimit(attribute, owner, "it is only for a dictionary");
            else
            {
                // A property can set the value of a constructor parameter again, and is set after it
                keywords.RemoveAll(item => item.Key == key);
                keywords.Add((key!, target == 1 ? value : node, Literals.ToJson(constant)));
            }
        }
    }

    private static bool IsKeyword(string? key) =>
        key is { Length: > 2 and <= 128 } && key.StartsWith("x-", StringComparison.Ordinal) && key != SchemaWriter.EnumDescriptions && key.Skip(2).All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
