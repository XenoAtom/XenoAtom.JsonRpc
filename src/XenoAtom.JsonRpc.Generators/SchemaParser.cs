// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Reads a class with a <c>[JsonRpcSchema]</c>, or with an attribute that derives from it.
/// </summary>
/// <remarks>
/// <see cref="TypeChecker"/> finds what JSON cannot have. This class finds what a schema needs beyond that: a description and a default value of each member, limits, and types that a person can edit as text.
/// Records and enums must be in the project so the generator can read their comments and initial values. A type with <c>[JsonRpcSchemaString]</c> needs only its attributes.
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
        if (attributes.Length > 1) parser.ReportRecord("it has more than one schema attribute");
        return parser.Parse();
    }

    private SchemaResult Parse()
    {
        if (_diagnostics.Count == 0 && !Names.IsWireName(_name)) _diagnostics.Report(Diagnostics.InvalidName, Attributes.GetLocation(_attribute), _name, "schema");
        if (_record.IsGenericType || !TypeChecker.IsVisible(_record))
        {
            ReportRecord(_record.IsGenericType ? "it cannot be generic or nested in a generic type" : "it and its enclosing types must be public or internal");
            return new SchemaResult(null, _diagnostics.ToArray());
        }

        if (Attributes.Find(_record, "JsonRpcSchemaStringAttribute") is not null)
        {
            ReportRecord("the root must be a JSON object, not a string");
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
            ReportRecord($"its schema has {Literals.ToText(size)} bytes. The limit is {Literals.ToText(MaxBytes)} bytes. Split it into several records");
            return new SchemaResult(null, _diagnostics.ToArray());
        }

        return new SchemaResult(new SchemaModel(TypeChecker.GetCode(_record), _name, json), default);
    }

    private void ReportRecord(string reason) => _diagnostics.Report(Diagnostics.InvalidSchema, _record, _record.Name, reason);

    private void ReportType(ISymbol owner, ITypeSymbol type, string reason) => _diagnostics.Report(Diagnostics.UnsupportedSchemaType, owner, type.ToDisplayString(), reason);

    private void ReportDefault(IPropertySymbol property, string reason) => _diagnostics.Report(Diagnostics.InvalidDefault, property, property.Name, reason);

    private void ReportLimit(AttributeData attribute, ISymbol owner, string reason)
    {
        var location = Attributes.GetLocation(attribute);
        if (location?.SourceTree is not { } tree || !_compilation.ContainsSyntaxTree(tree)) location = owner.Locations.FirstOrDefault(static item => item.IsInSource);
        _diagnostics.Report(Diagnostics.InvalidLimit, location, GetShortName(attribute), owner.Name, reason);
    }

    private static string GetShortName(AttributeData attribute)
    {
        const string suffix = "Attribute";
        var name = attribute.AttributeClass?.Name ?? "";
        return name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
    }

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
            ReportType(owner, type, "polymorphic records with derived types are not supported");
            return null;
        }

        for (INamedTypeSymbol? current = type; current is { SpecialType: not (SpecialType.System_Object or SpecialType.System_ValueType) }; current = current.BaseType)
        {
            foreach (var constructor in current.InstanceConstructors)
            {
                // A primary constructor has the syntax of its type
                var syntax = constructor.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken);
                if (syntax is ConstructorDeclarationSyntax)
                    ReportType(constructor, current, "the generator cannot determine which values a constructor body sets");
                if (syntax is TypeDeclarationSyntax declaration && declaration.BaseList?.Types.FirstOrDefault() is PrimaryConstructorBaseTypeSyntax { ArgumentList.Arguments.Count: > 0 } call)
                    _diagnostics.Report(Diagnostics.UnsupportedSchemaType, call.GetLocation(), current.Name, "arguments to a base constructor can change the initial values of inherited properties");
            }
        }

        if (definition.Documentation.Text.Length == 0) ReportDescription(type, type.Name);
        var node = new SchemaNode(TypeShape.Object) { Description = definition.Documentation.Text };
        ReadAttributes(node, type, GetSchemaAttributes(type));
        var properties = TypeChecker.GetProperties(TypeChecker.GetAllProperties(type));
        foreach (var model in definition.Properties)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (ParseProperty(definition, properties, model, level) is { } value) node.Members.Add(new SchemaMember(model.JsonName, value, model.IsRequired));
        }

        return node;
    }

    private void ReportDescription(ISymbol symbol, string name) => _diagnostics.Report(Diagnostics.MissingDescription, symbol, name, _name);

    private SchemaNode? ParseProperty(TypeDefinition record, List<IPropertySymbol> properties, PropertyModel model, int level)
    {
        var property = properties.First(property => property.Name == model.Name);
        if (model.Documentation.Text.Length == 0) ReportDescription(property, property.Name);
        if (ParseType(property.Type, model.Type, property, model.Documentation.Text, level) is not { } node) return null;

        var syntax = (property.PartialImplementationPart ?? property).DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken);
        if (syntax is PropertyDeclarationSyntax declaration && (declaration.ExpressionBody is not null ||
            declaration.AccessorList?.Accessors.Any(static accessor => accessor.Body is not null || accessor.ExpressionBody is not null) == true))
        {
            ReportType(property, property.Type, "use an auto-property because the generator cannot evaluate a getter or setter");
            return null;
        }

        var parameter = GetParameter(property);
        ReadAttributes(node, property, GetSchemaAttributes(property, parameter), level == 1 ? properties : null, record);
        if (model.IsRequired)
        {
            if (level == 1) ReportDefault(property, $"it is required, but the root record '{_record.Name}' must accept an empty JSON object");
        }
        else if (GetDefault(property.Type, parameter, (syntax as PropertyDeclarationSyntax)?.Initializer?.Value, node, out var problem) is { } json)
        {
            node.DefaultJson = json;
        }
        else
        {
            ReportDefault(property, problem);
        }

        return node;
    }

    /// <summary>Gets the parameter that declares a property of a positional record, or null.</summary>
    private IParameterSymbol? GetParameter(IPropertySymbol property) =>
        property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_cancellationToken) is ParameterSyntax parameter ? _compilation.GetSemanticModel(parameter.SyntaxTree).GetDeclaredSymbol(parameter, _cancellationToken) : null;

    private SchemaNode? ParseType(ITypeSymbol type, TypeReference reference, IPropertySymbol property, string description, int level)
    {
        switch (reference.Shape)
        {
            case <= TypeShape.String:
                var simple = new SchemaNode(reference.Shape) { CanBeNull = reference.CanBeNull, Description = description };
                var valueType = GetValueType(type);
                if (reference.Shape == TypeShape.String && Attributes.Find(valueType, "JsonRpcSchemaStringAttribute") is { } text)
                {
                    simple.IsWriteOnly = Attributes.GetProperty(text, "IsWriteOnly") is true;
                    ReadAttributes(simple, property, GetSchemaAttributes(valueType));
                }

                return simple;

            case TypeShape.Enum:
                return ParseEnum(type, reference, property, description);

            case TypeShape.List or TypeShape.Dictionary:
                if (reference.CanBeNull) return Fail("lists and dictionaries cannot be null. Use [] for an empty collection");
                var isList = reference.Shape == TypeShape.List;
                var last = isList ? level + 1 : level + 2; // The dictionary and its records
                if (last > MaxLevels) return Fail($"it reaches level {Literals.ToText(last)}. The limit is {Literals.ToText(MaxLevels)} levels, counting the root record, dictionaries, records and lists");
                var element = reference.Element!;
                if (isList ? element.Shape is not (<= TypeShape.String or TypeShape.Enum) : element.Shape != TypeShape.Object)
                    return Fail(isList ? "list elements must be booleans, numbers, strings or enum values. For records, use Dictionary<string, T>" : "the values of a dictionary must be records");
                if (element.CanBeNull) return Fail("the values of a list or a dictionary cannot be null");

                var elementType = type is IArrayTypeSymbol array ? array.ElementType : ((INamedTypeSymbol)type).TypeArguments.Last();
                var value = isList ? ParseType(elementType, element, property, "", last) : ParseObject((INamedTypeSymbol)elementType, property, last);
                return value is null ? null : new SchemaNode(reference.Shape) { Description = description, Element = value };

            case TypeShape.Object:
                return Fail("a nested record must be a value in a Dictionary<string, T>");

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
            ReportType(property, symbol, "[Flags] is not supported. Use a list of enum values instead");
            return null;
        }

        foreach (var value in definition.Values.Where(static value => value.Documentation.Text.Length == 0))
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
    /// <param name="propertyType">The type of the property.</param>
    /// <param name="parameter">The parameter of a positional record, or null.</param>
    /// <param name="expression">The initial value of an auto-property, or null.</param>
    /// <param name="node">Its schema, with its limits.</param>
    /// <param name="problem">Why there is none, when the result is null.</param>
    private string? GetDefault(ITypeSymbol propertyType, IParameterSymbol? parameter, ExpressionSyntax? expression, SchemaNode node, out string problem)
    {
        const string noConstant = "its initial value must be a constant, null where the type allows it, or [] for an empty list or dictionary";
        problem = "";
        var type = GetValueType(propertyType);
        object? value = parameter is { HasExplicitDefaultValue: true } ? parameter.ExplicitDefaultValue : null;
        if (node.Shape == TypeShape.String && type.SpecialType != SpecialType.System_String)
        {
            // Check the result of the conversion, not the constant passed to it. Never quote a possible password.
            if (node.CanBeNull && value is null && (expression is null || IsNullInitializer(expression))) return "null";
            problem = "an optional member with [JsonRpcSchemaString] must allow null and default to null";
            return null;
        }

        if (expression is not null)
        {
            while (expression is PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppression) expression = suppression.Operand;
            if (expression is CollectionExpressionSyntax { Elements.Count: 0 } && node.Element is not null) return node.Shape == TypeShape.List ? "[]" : "{}";
            var constant = _compilation.GetSemanticModel(expression.SyntaxTree).GetConstantValue(expression, _cancellationToken);
            if (!constant.HasValue)
            {
                problem = noConstant;
                return null;
            }

            value = constant.Value;
        }

        if (value is null)
        {
            if (node.CanBeNull) return "null";
            if (type.IsReferenceType)
            {
                problem = node.Element is null ? "its type does not allow null. Give it a non-null initial value" : "a collection cannot be null. Use [] for an empty collection";
                return null;
            }

            // The compiler also gives null for a parameter with the default value of a struct.
            if (node.Shape == TypeShape.List) return "[]"; // default(ReadOnlyMemory<T>)
            value = node.Shape == TypeShape.Boolean ? false : 0;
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
            if (json is null) problem = node.Element is null ? "JSON cannot represent this value" : noConstant;
        }

        return json is null ? null : CheckLimits(node, json, value as string, out problem);
    }

    private bool IsNullInitializer(ExpressionSyntax expression)
    {
        var model = _compilation.GetSemanticModel(expression.SyntaxTree);
        if (expression.Parent is not EqualsValueClauseSyntax clause || model.GetOperation(clause, _cancellationToken) is not IPropertyInitializerOperation initializer) return false;

        // A nullable struct's default is null but does not have a constant value in Roslyn.
        return initializer.Value is { ConstantValue: { HasValue: true, Value: null } } or IDefaultValueOperation ||
            initializer.Value.Syntax.IsKind(SyntaxKind.DefaultLiteralExpression);
    }

    /// <summary>Gets the JSON name of a value of an enum, also when the constant has another type, such as 0.</summary>
    private static string? FindEnumValue(INamedTypeSymbol type, object value)
    {
        if (value is not (byte or sbyte or short or ushort or int or uint or long or ulong)) return null;
        var bits = Literals.ToBits(value);
        var field = type.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(field => field.HasConstantValue && Literals.ToBits(field.ConstantValue!) == bits);
        return field is null ? null : Literals.ToJson(Attributes.GetEnumJsonName(field));
    }

    private static string? CheckLimits(SchemaNode node, string json, string? text, out string problem)
    {
        problem = "";
        if (node.Minimum is { } minimum && Compare(json, minimum, node.Shape) < 0) problem = $"{json} is below the minimum {minimum}";
        else if (node.Maximum is { } maximum && Compare(json, maximum, node.Shape) > 0) problem = $"{json} is above the maximum {maximum}";
        else if (text is not null)
        {
            var length = GetLength(text);
            if (length < 0) problem = "the string contains an unpaired UTF-16 surrogate";
            else if (node.MinLength is { } minLength && length < minLength) problem = $"the string is shorter than {Literals.ToText(minLength)} characters";
            else if (node.MaxLength is { } maxLength && length > maxLength) problem = $"the string is longer than {Literals.ToText(maxLength)} characters";
        }

        return problem.Length == 0 ? json : null;
    }

    /// <summary>Counts Unicode code points as JSON Schema does. Returns -1 for an unpaired surrogate.</summary>
    private static int GetLength(string text)
    {
        var length = text.Length;
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i])) continue;
            if (!char.IsSurrogatePair(text, i)) return -1;
            length--;
            i++;
        }

        return length;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Limits, keywords and replacements

    // An override can itself be positional. Include its parameter each time we follow the chain of overrides.
    private IEnumerable<AttributeData> GetSchemaAttributes(ISymbol owner) =>
        GetSchemaAttributes(owner, owner is IPropertySymbol property ? GetParameter(property) : null);

    // Roslyn returns only directly declared attributes. A positional parameter can override an inherited attribute just as its property can.
    private IEnumerable<AttributeData> GetSchemaAttributes(ISymbol owner, IParameterSymbol? parameter)
    {
        var declared = owner.GetAttributes();
        if (parameter is not null) declared = declared.AddRange(parameter.GetAttributes());
        foreach (var attribute in declared) yield return attribute;

        ISymbol? parent = owner switch
        {
            IPropertySymbol property => property.OverriddenProperty,
            INamedTypeSymbol { BaseType.SpecialType: SpecialType.None } type => type.BaseType,
            _ => null,
        };
        if (parent is null) yield break;

        foreach (var attribute in GetSchemaAttributes(parent))
        {
            AttributeData? usage = null;
            for (var type = attribute.AttributeClass; type is not null && usage is null; type = type.BaseType)
                usage = type.GetAttributes().FirstOrDefault(static item => Attributes.Is(item.AttributeClass, "System", "AttributeUsageAttribute"));

            if (Attributes.GetProperty(usage, "Inherited") is false) continue;
            if (Attributes.GetProperty(usage, "AllowMultiple") is not true &&
                declared.Any(item => SymbolEqualityComparer.Default.Equals(item.AttributeClass, attribute.AttributeClass))) continue;
            yield return attribute;
        }
    }

    /// <summary>
    /// Reads the attributes of a property or type. Only a property can name a member of its record.
    /// Only a property of the root record has a list of possible replacements.
    /// </summary>
    private void ReadAttributes(SchemaNode node, ISymbol owner, IEnumerable<AttributeData> attributes, List<IPropertySymbol>? rootProperties = null, TypeDefinition? record = null)
    {
        // A limit of a list counts for each of its values
        var value = node.Shape == TypeShape.List ? node.Element! : node;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var attribute in attributes)
        {
            // The compiler reports an attribute without a constructor
            if (attribute.AttributeConstructor is null || attribute.AttributeClass is not { } type) continue;
            if (IsReplacedBy(attribute) || Attributes.Is(type, Attributes.Library, "MaxCountAttribute") || Attributes.IsOrDerivesFrom(type, DataAnnotations, "ValidationAttribute"))
            {
                if (!seen.Add(type.MetadataName)) ReportLimit(attribute, owner, "set it on either the property or its parameter, not both");
                else if (IsReplacedBy(attribute)) ReadReplacedBy(attribute, owner, node, rootProperties);
                else if (Attributes.Is(type, Attributes.Library, "MaxCountAttribute")) ReadMaxCount(attribute, owner, node);
                else if (Attributes.Is(type, DataAnnotations, "RangeAttribute")) ReadRange(attribute, owner, value);
                else if (Attributes.Is(type, DataAnnotations, "StringLengthAttribute")) ReadStringLength(attribute, owner, value);
                else ReportLimit(attribute, owner, "only [Range], [StringLength] and [MaxCount] are supported");
            }

            ReadKeywords(attribute, owner, node, value, record);
        }
    }

    private static bool IsReplacedBy(AttributeData attribute) => Attributes.Is(attribute.AttributeClass, Attributes.Library, "ReplacedByAttribute");

    /// <summary>Finds the property that replaces another one. It must be the newest one, so that a reader needs only one step from each old member to the new one.</summary>
    private void ReadReplacedBy(AttributeData attribute, ISymbol owner, SchemaNode node, List<IPropertySymbol>? rootProperties)
    {
        var argument = attribute.ConstructorArguments.FirstOrDefault();
        if (argument.Kind == TypedConstantKind.Error) return; // The compiler reports it
        var name = Attributes.GetValue(argument) as string;
        if (rootProperties is null) ReportLimit(attribute, owner, $"it is only for a property of the root record '{_record.Name}'");
        else if (string.IsNullOrEmpty(name)) ReportLimit(attribute, owner, $"use the C# name of a public property in the schema of '{_record.Name}'");
        else if (name == owner.Name) ReportLimit(attribute, owner, "a property cannot replace itself");
        else if (rootProperties.FirstOrDefault(property => property.Name == name) is not { } target)
            ReportLimit(attribute, owner, $"'{name}' is not the C# name of a public property in the schema of '{_record.Name}'");
        else if (GetSchemaAttributes(target).Any(IsReplacedBy)) ReportLimit(attribute, owner, $"'{name}' is replaced too. Use the name of the newest property");
        else node.ReplacedBy = Attributes.GetJsonName(target);
    }

    private void ReadMaxCount(AttributeData attribute, ISymbol owner, SchemaNode node)
    {
        if (Attributes.GetArgument(attribute, 0) is not int count) return;
        if (node.Element is null) ReportLimit(attribute, owner, "it is only for a list or a dictionary");
        else if (count < 1) ReportLimit(attribute, owner, "the count must be at least 1");
        else node.MaxCount = count;
    }

    private void ReadStringLength(AttributeData attribute, ISymbol owner, SchemaNode node)
    {
        if (Attributes.GetArgument(attribute, 0) is not int maximum) return;
        var minimum = Attributes.GetProperty(attribute, "MinimumLength") as int? ?? 0;
        if (node.Shape != TypeShape.String) ReportLimit(attribute, owner, "it applies only to a string or a list of strings");
        else if (minimum < 0 || maximum < minimum) ReportLimit(attribute, owner, "lengths must be nonnegative and the minimum must not exceed the maximum");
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
            ReportLimit(attribute, owner, "only inclusive limits are supported");
            return;
        }

        if (Attributes.GetArgument(attribute, 0) is not { } first || Attributes.GetArgument(attribute, 1) is not { } second) return;
        if (!TryGetLimit(first, node.Shape, double.NegativeInfinity, out var minimum) || !TryGetLimit(second, node.Shape, double.PositiveInfinity, out var maximum))
        {
            ReportLimit(attribute, owner, "one of the limits cannot be represented by the value type. Use double.NegativeInfinity or double.PositiveInfinity for an open end");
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

        // The decimal conversion of a double can lose significant digits. Use its round-trip text.
        if (shape == TypeShape.Decimal && value is double limit)
        {
            if (!decimal.TryParse(Literals.ToText(limit), NumberStyles.Float, CultureInfo.InvariantCulture, out var amount)) return false;
            if ((double)amount != limit) return false;
            value = amount;
        }

        json = Literals.ToJson(value, shape);
        if (json is null || shape != TypeShape.Single) return json is not null;

        // A float in [Range] was promoted to double. Otherwise require its JSON to preserve the bound.
        var bound = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        return (float)bound == bound || double.TryParse(json, NumberStyles.Float, CultureInfo.InvariantCulture, out var written) && written == bound;
    }

    /// <summary>Compares two numbers in JSON that the type can have.</summary>
    private static int Compare(string first, string second, TypeShape shape) => shape is TypeShape.Single or TypeShape.Double
        ? double.Parse(first, NumberStyles.Float, CultureInfo.InvariantCulture).CompareTo(double.Parse(second, NumberStyles.Float, CultureInfo.InvariantCulture))
        : decimal.Parse(first, NumberStyles.Float, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(second, NumberStyles.Float, CultureInfo.InvariantCulture));

    /// <summary>Reads the parameters and properties of an attribute with a <c>[JsonRpcSchemaKeyword]</c>.</summary>
    private void ReadKeywords(AttributeData attribute, ISymbol owner, SchemaNode node, SchemaNode value, TypeDefinition? record)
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
            if (target.Keywords.Any(item => item.Key == key)) ReportLimit(attribute, owner, $"another attribute already specifies '{key}'");
            else target.Keywords.Add((key, json));
        }

        void Read(ISymbol member, TypedConstant constant)
        {
            if (constant.Kind == TypedConstantKind.Error || Attributes.Find(member, "JsonRpcSchemaKeywordAttribute") is not { } keyword) return;
            var key = Attributes.GetArgument(keyword, 0) as string;
            if (!IsKeyword(key))
            {
                ReportLimit(attribute, owner, $"'{key}' is not a valid keyword. Use 'x-' followed by 1 to 126 lowercase letters, digits or hyphens. '{SchemaWriter.EnumDescriptions}', '{SchemaWriter.Marker}' and '{SchemaWriter.ReplacedBy}' are reserved");
                return;
            }

            // The values of JsonRpcSchemaTarget
            var target = Attributes.GetProperty(keyword, "Target") as int? ?? 0;
            if (target is < 0 or > 2) ReportLimit(attribute, owner, "Target must be Value, Text or Keys");
            else if (target == 1 && value.Shape != TypeShape.String) ReportLimit(attribute, owner, "it applies only to a string or a list of strings");
            else if (target == 2 && node.Shape != TypeShape.Dictionary) ReportLimit(attribute, owner, "it is only for a dictionary");
            else if (Literals.HasUnnamedEnum(constant)) ReportLimit(attribute, owner, $"'{key}' needs a named enum value");
            else
            {
                // A named argument can override a constructor argument, but only on the same node.
                var destination = target == 1 ? value : node;
                keywords.RemoveAll(item => item.Key == key && item.Node == destination);
                if (constant.IsNull) return;
                var isPropertyName = Attributes.GetProperty(keyword, "IsPropertyName") is true;
                if (!isPropertyName && Attributes.GetValue(constant) is false) return;
                var json = isPropertyName ? GetPropertyNames(constant) : Literals.ToJson(constant);
                if (json is not null) keywords.Add((key!, destination, json));
            }
        }

        string? GetPropertyNames(TypedConstant constant)
        {
            if (record is null)
            {
                ReportLimit(attribute, owner, "apply this keyword to a property or its positional parameter");
                return null;
            }

            const string invalidValue = "the value must be a string or an array of strings";
            if (constant.Kind != TypedConstantKind.Array) return GetName(constant);
            if (constant.Type is not IArrayTypeSymbol { ElementType.SpecialType: SpecialType.System_String })
            {
                ReportLimit(attribute, owner, invalidValue);
                return null;
            }

            var names = constant.Values.Select(GetName).ToArray();
            return Array.IndexOf(names, null) < 0 ? $"[{string.Join(",", names)}]" : null;

            string? GetName(TypedConstant item)
            {
                if (Attributes.GetValue(item) is not string name) ReportLimit(attribute, owner, invalidValue);
                else if (record.Properties.FirstOrDefault(property => property.Name == name) is { } target) return Literals.ToJson(target.JsonName);
                else ReportLimit(attribute, owner, $"'{name}' is not the C# name of a public property in the schema of '{record.Name}'");
                return null;
            }
        }
    }

    private static bool IsKeyword(string? key) =>
        key is { Length: > 2 and <= 128 } && key.StartsWith("x-", StringComparison.Ordinal) && key is not (SchemaWriter.EnumDescriptions or SchemaWriter.Marker or SchemaWriter.ReplacedBy) && key.Skip(2).All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
}
