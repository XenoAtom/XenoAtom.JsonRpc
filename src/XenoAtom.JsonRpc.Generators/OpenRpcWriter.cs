// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System.Security.Cryptography;
using System.Text;

namespace XenoAtom.JsonRpc.Generators;

/// <param name="Json">The document.</param>
/// <param name="Hash">The hash of the document without the text of its documentation.</param>
internal readonly record struct ContractDescription(string Json, string Hash);

/// <summary>
/// Writes the public description of a contract: an OpenRPC 1.4 document, whose schemas are JSON Schema draft 7.
/// </summary>
/// <remarks>
/// <para>
/// Projects commit this document, and <c>ContractComparer</c> of XenoAtom.JsonRpc.Build compares it with the one of a later build, also of a later version of this library.
/// So the schema of a simple type must never change, and what is added here must not look like a change of the contract there.
/// </para>
/// <para>
/// The document has these members that are not in OpenRPC or JSON Schema:
/// </para>
/// <list type="table">
/// <item><term><c>x-max-attachments</c></term><description>Of <c>info</c>: how many attachments a message can carry.</description></item>
/// <item><term><c>x-permission</c></term><description>Of a method: the <c>name</c> of the permission that the caller needs, and the other <c>arguments</c> of its attribute.</description></item>
/// <item><term><c>x-stream</c></term><description>Of a method: it sends many values, and its result is the schema of one of them.</description></item>
/// <item><term><c>x-one-way</c></term><description>Of a method: it is a notification without an answer.</description></item>
/// <item><term><c>x-idempotent</c></term><description>Of a method: the caller can send the call again when the connection was lost.</description></item>
/// <item><term><c>x-deadline-seconds</c></term><description>Of a method: how long a caller waits for the answer.</description></item>
/// <item><term><c>x-default</c></term><description>Of a parameter: a default value that JSON has no text for, for example <c>NaN</c>.</description></item>
/// <item><term><c>x-attachment</c></term><description>Of a schema: the value is an attachment of the message, and its JSON is that of the transport.</description></item>
/// <item><term><c>x-object</c></term><description>Of a schema: the value is an object with a connection of its own, and <c>$object</c> is the position of the attachment with its other end. Of a method: it is called on the connection of this object. The value is the full name of the object, for example <c>melody.display/surface</c>.</description></item>
/// <item><term><c>x-flags</c></term><description>Of a schema: the names that its text can contain, with a comma and a space between them.</description></item>
/// <item><term><c>x-enum-descriptions</c></term><description>Of an enum: the documentation of its values.</description></item>
/// <item><term><c>x-omitted</c></term><description>Of an object in an answer: the members that are left out for some values. All others are always there.</description></item>
/// </list>
/// </remarks>
internal sealed class OpenRpcWriter
{
    private readonly ContractModel _contract;
    private readonly bool _withDocumentation;
    private readonly JsonText _json = new();
    private readonly Dictionary<string, TypeDefinition> _types;
    private readonly HashSet<string> _used = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);

    private OpenRpcWriter(ContractModel contract, bool withDocumentation)
    {
        _contract = contract;
        _withDocumentation = withDocumentation;
        _types = contract.Types.ToDictionary(static type => type.Code, StringComparer.Ordinal);
    }

    /// <summary>
    /// Writes the description of a contract.
    /// </summary>
    public static ContractDescription Write(ContractModel contract)
    {
        // The hash is that of the document that the contract would have without any documentation, in UTF-8. Only WriteDocumentation and WriteValueDocumentation
        // know the difference, so they say exactly what the hash does not contain: each "description" of OpenRPC and JSON Schema, and "x-enum-descriptions".
        var bytes = Encoding.UTF8.GetBytes(new OpenRpcWriter(contract, withDocumentation: false).Write());
        using var algorithm = SHA256.Create();
        var hash = string.Concat(algorithm.ComputeHash(bytes).Select(static value => value.ToString("x2")));
        return new ContractDescription(new OpenRpcWriter(contract, withDocumentation: true).Write(), "sha256:" + hash);
    }

    private string Write()
    {
        foreach (var method in _contract.Methods.Concat(_contract.Objects.SelectMany(static item => item.Methods)))
        {
            foreach (var parameter in method.Parameters) AddUsed(parameter.Type);
            if (method.Result is { } result) AddUsed(result);
        }

        AddNames();
        _json.StartObject();
        _json.Write("openrpc", "\"1.4.0\"");
        _json.StartObject("info");
        _json.Write("title", Literals.ToJson(_contract.Name));
        _json.Write("version", $"\"{Literals.ToText(_contract.Version)}.{Literals.ToText(_contract.Minor)}\"");
        WriteDocumentation(_contract.Documentation);
        if (_contract.MaxAttachments > 0) _json.Write("x-max-attachments", Literals.ToText(_contract.MaxAttachments));
        _json.EndObject();

        _json.StartArray("methods");
        foreach (var method in _contract.Methods) WriteMethod(method);
        foreach (var item in _contract.Objects)
        {
            foreach (var method in item.Methods) WriteMethod(method, item.WireName);
        }

        _json.EndArray();

        if (_names.Count > 0)
        {
            _json.StartObject("components");
            _json.StartObject("schemas");
            foreach (var pair in _names.OrderBy(static pair => pair.Value, StringComparer.Ordinal)) WriteDefinition(pair.Value, _types[pair.Key]);
            _json.EndObject();
            _json.EndObject();
        }

        _json.EndObject();
        return _json.ToString();
    }

    private void WriteDocumentation(Description documentation)
    {
        if (_withDocumentation && documentation.Text.Length > 0) _json.Write("description", Literals.ToJson(documentation.Text));
    }

    private void WriteValueDocumentation(TypeDefinition type)
    {
        if (!_withDocumentation || type.Values.All(static value => value.Documentation.Text.Length == 0)) return;
        _json.StartObject("x-enum-descriptions");
        foreach (var value in type.Values.Where(static value => value.Documentation.Text.Length > 0)) _json.Write(value.JsonName, Literals.ToJson(value.Documentation.Text));
        _json.EndObject();
    }

    /// <summary>Finds the types that get a schema of their own. A type that is only one of the derived types of another one is written there.</summary>
    private void AddUsed(TypeReference type)
    {
        while (type.Element is { } element) type = element;
        if (!_types.TryGetValue(type.Code, out var definition) || !_used.Add(type.Code)) return;
        foreach (var property in definition.Properties) AddUsed(property.Type);
        foreach (var property in definition.DerivedTypes.SelectMany(derived => _types[derived.Code].Properties)) AddUsed(property.Type);
    }

    /// <summary>
    /// Gives each schema the plain name of its type. When several types have the same one, each of them gets its full name with namespace and outer types instead,
    /// so no name depends on the order of the types.
    /// </summary>
    private void AddNames()
    {
        foreach (var group in _used.GroupBy(code => _types[code].Name, StringComparer.Ordinal))
        {
            var isUnique = !group.Skip(1).Any();
            foreach (var code in group) _names.Add(code, isUnique ? group.Key : code.Replace("global::", "").Replace("@", ""));
        }
    }

    private void WriteMethod(MethodModel method, string? objectName = null)
    {
        _json.StartObject();
        _json.Write("name", Literals.ToJson(method.WireName));
        WriteDocumentation(method.Documentation);
        _json.Write("paramStructure", "\"either\"");
        _json.StartArray("params");
        foreach (var parameter in method.Parameters)
        {
            _json.StartObject();
            _json.Write("name", Literals.ToJson(parameter.Name));
            WriteDocumentation(parameter.Documentation);
            _json.Write("required", parameter.Default is null ? "true" : "false");
            _json.StartObject("schema");
            // The code of the only values without JSON is double.NaN, float.PositiveInfinity, ...
            var defaultWithoutJson = parameter.Default is { Json: null } value ? value.Code.Substring(value.Code.IndexOf('.') + 1) : null;
            WriteReference(parameter.Type, documentation: null, parameter.Default?.Json, defaultWithoutJson);
            _json.EndObject();
            _json.EndObject();
        }

        _json.EndArray();
        if (!method.IsOneWay)
        {
            // Without a result, OpenRPC would call the method a notification
            _json.StartObject("result");
            _json.Write("name", "\"result\"");
            WriteDocumentation(method.ResultDocumentation);
            _json.StartObject("schema");
            if (method.Result is { } result) WriteReference(result);
            else _json.Write("type", "\"null\"");
            _json.EndObject();
            _json.EndObject();
        }

        if (objectName is not null) _json.Write("x-object", Literals.ToJson(objectName));
        if (method.Return == ReturnKind.Stream) _json.Write("x-stream", "true");
        if (method.IsOneWay) _json.Write("x-one-way", "true");
        if (method.IsIdempotent) _json.Write("x-idempotent", "true");
        if (method.Deadline is { } deadline) _json.Write("x-deadline-seconds", Literals.ToText(deadline));
        if (method.Permission is { } permission) WritePermission(permission);
        _json.EndObject();
    }

    private void WritePermission(PermissionModel permission)
    {
        _json.StartObject("x-permission");
        _json.Write("name", Literals.ToJson(permission.Name));
        if (permission.Arguments.Count > 0)
        {
            // A property can set the value of a constructor parameter again, and is set after it
            _json.StartObject("arguments");
            foreach (var group in permission.Arguments.GroupBy(static argument => argument.Name, StringComparer.Ordinal)) _json.Write(group.Key, group.Last().Json);
            _json.EndObject();
        }

        _json.EndObject();
    }

    /// <summary>Writes the members of the schema where a type is used.</summary>
    private void WriteReference(TypeReference type, Description? documentation = null, string? defaultJson = null, string? defaultWithoutJson = null)
    {
        documentation ??= "";
        WriteDocumentation(documentation);
        if (_names.TryGetValue(type.Code, out var name))
        {
            // JSON Schema draft 7 ignores what is beside a "$ref"
            var reference = Literals.ToJson("#/components/schemas/" + Uri.EscapeDataString(name));
            var combination = type.CanBeNull ? "anyOf" : defaultJson is not null || (_withDocumentation && documentation.Text.Length > 0) ? "allOf" : null;
            if (combination is null)
            {
                _json.Write("$ref", reference);
            }
            else
            {
                _json.StartArray(combination);
                WriteSingle("$ref", reference);
                if (type.CanBeNull) WriteSingle("type", "\"null\"");
                _json.EndArray();
            }
        }
        else
        {
            var (jsonType, others) = GetSimpleSchema(type.Shape);
            _json.Write("type", type.CanBeNull ? $"[\"{jsonType}\", \"null\"]" : $"\"{jsonType}\"");
            foreach (var (key, value) in others) _json.Write(key, value);
            if (type.Element is { } element)
            {
                _json.StartObject(type.Shape == TypeShape.List ? "items" : "additionalProperties");
                WriteReference(element);
                _json.EndObject();
            }
        }

        if (defaultJson is not null) _json.Write("default", defaultJson);
        if (defaultWithoutJson is not null) _json.Write("x-default", Literals.ToJson(defaultWithoutJson));
    }

    private void WriteSingle(string name, string value)
    {
        _json.StartObject();
        _json.Write(name, value);
        _json.EndObject();
    }

    /// <summary>Gets the type of a schema and its other keywords. They are a part of each published file, so they never change.</summary>
    public static (string Type, (string Name, string Json)[] Others) GetSimpleSchema(TypeShape shape) => shape switch
    {
        TypeShape.Boolean => ("boolean", []),
        TypeShape.Byte => GetRange("0", "255"),
        TypeShape.SByte => GetRange("-128", "127"),
        TypeShape.Int16 => GetRange("-32768", "32767"),
        TypeShape.UInt16 => GetRange("0", "65535"),
        TypeShape.Int32 => GetRange("-2147483648", "2147483647"),
        TypeShape.UInt32 => GetRange("0", "4294967295"),
        // Not their ranges, because many readers of JSON would round these numbers
        TypeShape.Int64 => ("integer", [("format", "\"int64\"")]),
        TypeShape.UInt64 => ("integer", [("format", "\"uint64\""), ("minimum", "0")]),
        TypeShape.Single => ("number", [("format", "\"float\"")]),
        TypeShape.Double => ("number", [("format", "\"double\"")]),
        TypeShape.Decimal => ("number", [("format", "\"decimal\"")]),
        TypeShape.String => ("string", []),
        TypeShape.Guid => ("string", [("format", "\"uuid\"")]),
        // Not the format date-time, because the time zone is missing when the DateTime has none
        TypeShape.DateTime => ("string", [("pattern", Literals.ToJson(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})?$"))]),
        TypeShape.DateTimeOffset => ("string", [("format", "\"date-time\"")]),
        // Days, hours, minutes, seconds and fractions: the format duration of JSON Schema is another one
        TypeShape.TimeSpan => ("string", [("pattern", Literals.ToJson(@"^-?([0-9]{1,8}\.)?([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](\.[0-9]{1,7})?$"))]),
        TypeShape.Bytes or TypeShape.ByteMemory => ("string", [("contentEncoding", "\"base64\"")]),
        TypeShape.List => ("array", []),
        TypeShape.Dictionary => ("object", []),
        _ => throw new ArgumentOutOfRangeException(nameof(shape)),
    };

    private static (string Type, (string Name, string Json)[] Others) GetRange(string minimum, string maximum) => ("integer", [("minimum", minimum), ("maximum", maximum)]);

    /// <summary>Writes the schema of an enum, an object, an attachment or a connected object.</summary>
    private void WriteDefinition(string name, TypeDefinition type)
    {
        _json.StartObject(name);
        WriteDocumentation(type.Documentation);
        if (type.Shape == TypeShape.Attachment)
        {
            _json.Write("x-attachment", "true");
        }
        else if (type.Shape == TypeShape.ConnectedObject)
        {
            _json.Write("type", "\"object\"");
            _json.StartObject("properties");
            _json.StartObject("$object");
            _json.Write("type", "\"integer\"");
            _json.Write("minimum", "0");
            _json.EndObject();
            _json.EndObject();
            _json.WriteArray("required", ["$object"]);
            _json.Write("x-object", Literals.ToJson(type.WireName!));
        }
        else if (type.Shape == TypeShape.Enum)
        {
            WriteEnum(type);
        }
        else if (type.Discriminator is null)
        {
            WriteObject(type, type.Usage);
        }
        else
        {
            // The derived types are written here and not as references: used alone, they do not have the discriminator.
            _json.StartArray("oneOf");
            foreach (var derived in type.DerivedTypes)
            {
                var definition = _types[derived.Code];
                _json.StartObject();
                _json.Write("title", Literals.ToJson(definition.Name));
                WriteDocumentation(definition.Documentation);
                WriteObject(definition, type.Usage, type.Discriminator, derived.DiscriminatorJson);
                _json.EndObject();
            }

            _json.EndArray();
        }

        _json.EndObject();
    }

    private void WriteEnum(TypeDefinition type)
    {
        var names = type.Values.Select(static value => value.JsonName);
        if (!type.IsFlags)
        {
            _json.Write("type", "\"string\"");
            _json.WriteArray("enum", names);
        }
        else
        {
            // Several names are one text: "Read, Write"
            var name = $"({string.Join("|", names.Select(Escape))})";
            var pattern = Literals.ToJson($"^{name}(, {name})*$");
            if (type.HasZero)
            {
                _json.Write("type", "\"string\"");
                _json.Write("pattern", pattern);
            }
            else
            {
                // Without a name for 0, no flag at all is the number
                _json.StartArray("anyOf");
                _json.StartObject();
                _json.Write("type", "\"string\"");
                _json.Write("pattern", pattern);
                _json.EndObject();
                WriteSingle("const", "0");
                _json.EndArray();
            }

            _json.WriteArray("x-flags", names);
        }

        WriteValueDocumentation(type);

        // Not Regex.Escape, which also escapes characters that JavaScript does not allow to be escaped
        static string Escape(string text) => string.Concat(text.Select(static c => @"\^$.|?*+()[]{}/".IndexOf(c) < 0 ? c.ToString() : "\\" + c));
    }

    /// <summary>
    /// Writes an object. What it says must be true for the one who writes the object and for the one who reads it:
    /// <list type="bullet">
    /// <item><description>In a request, a member is required when the service refuses the object without it, and other members are refused.</description></item>
    /// <item><description>In an answer, a member is required when the service always writes it. Other members are possible, because a newer service can send them.</description></item>
    /// <item><description>In both, only what both say: the required members of the request, and nothing about other members.</description></item>
    /// </list>
    /// </summary>
    private void WriteObject(TypeDefinition type, TypeUsage usage, string? discriminator = null, string? discriminatorJson = null)
    {
        _json.Write("type", "\"object\"");
        _json.StartObject("properties");
        if (discriminator is not null)
        {
            _json.StartObject(discriminator);
            _json.Write("const", discriminatorJson!);
            _json.EndObject();
        }

        foreach (var property in type.Properties)
        {
            _json.StartObject(property.JsonName);
            WriteReference(property.Type, property.Documentation, property.DefaultJson);
            _json.EndObject();
        }

        _json.EndObject();
        var required = type.Properties.Where(property => usage == TypeUsage.Answer ? !property.CanBeOmitted : property.IsRequired).Select(static property => property.JsonName).ToList();
        if (discriminator is not null) required.Insert(0, discriminator);
        if (required.Count > 0) _json.WriteArray("required", required);
        if (usage == TypeUsage.Request) _json.Write("additionalProperties", "false");
        if ((usage & TypeUsage.Answer) != 0 && type.Properties.Any(static property => property.CanBeOmitted)) _json.WriteArray("x-omitted", type.Properties.Where(static property => property.CanBeOmitted).Select(static property => property.JsonName));
    }
}
