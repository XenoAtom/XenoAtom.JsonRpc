// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace XenoAtom.JsonRpc.Build;

/// <summary>
/// A difference between a published contract or schema and the current one.
/// </summary>
/// <param name="isBreaking">Whether programs that use the published contract stop working.</param>
/// <param name="text">What has changed, as a part of a sentence.</param>
/// <param name="place">Texts that lead to the place in the published file, one after the other.</param>
internal sealed class ContractChange(bool isBreaking, string text, string[] place)
{
    public bool IsBreaking { get; } = isBreaking;

    public string Text { get; } = text;

    public string[] Place { get; } = place;
}

/// <summary>
/// Compares two descriptions of a contract with the same major version. A published version only grows: a client that was made for it works with each service that has the same
/// major version and an equal or higher minor version.
/// </summary>
/// <remarks>
/// <para>What a change means depends on who writes the value. The service refuses members of a request that it does not know. A client ignores members of an answer that it does not know, but cannot read a value that it does not know.</para>
/// <code>
/// Change                                              | In a request  | In an answer (results, values of streams)
/// ----------------------------------------------------+---------------+------------------------------------------
/// Method gone, or renamed                             | breaking
/// Method new                                          | compatible
/// Call, stream or notification, and it was another    | breaking
/// [Idempotent] gone: clients send the call again      | breaking
/// [Idempotent] new                                    | compatible
/// [Deadline] other, new or gone                       | compatible
/// Permission new, or another name                     | breaking: callers do not have it
/// Permission gone, or other arguments                 | compatible
/// MaxAttachments lower                                | breaking
/// MaxAttachments higher, and an answer can have more  | breaking: an older client refuses it
/// MaxAttachments higher otherwise                     | compatible
/// Parameter gone, renamed, or at another position     | breaking      | -
/// Parameter new, with a default value                 | compatible    | -
/// Parameter new, without a default value              | breaking      | -
/// Parameter gets a default value, or another one      | compatible    | -
/// Parameter loses its default value                   | breaking      | -
/// Another type, also a larger number                  | breaking      | breaking
/// Can be null, and could not                          | compatible    | breaking
/// Cannot be null, and could                           | breaking      | compatible
/// Member gone, or renamed                             | breaking      | breaking
/// Member new, optional                                | compatible    | compatible
/// Member new, required                                | breaking      | compatible
/// Member required, and was optional                   | breaking      | -
/// Member optional, and was required                   | compatible    | -
/// Member left out for some values, and never was      | -             | breaking
/// Member never left out, and was for some values      | -             | compatible
/// Other default value of a member                     | compatible    | compatible
/// Value of an enum, or derived type, gone             | breaking      | compatible
/// Value of an enum, or derived type, new              | compatible    | breaking
/// Another discriminator                               | breaking      | breaking
/// Type with another name and the same JSON            | compatible, because generated clients use the name
/// Attachment with another name                        | breaking, because its JSON is not known
/// Object with a connection of its own, another name   | -             | breaking, as for its methods, which have this name
/// Documentation, order of methods, members and values | no change
/// </code>
/// <para>
/// A type that is used in both directions gets the changes of both columns. What this class does not know is no change either: a newer version of this library can write
/// more into a description, and must not ask for a new version of each contract.
/// </para>
/// </remarks>
internal sealed class ContractComparer
{
    private const string SchemaPrefix = "#/components/schemas/";

    private readonly JsonElement _old;
    private readonly JsonElement _new;
    private readonly List<ContractChange> _changes = [];
    private readonly Dictionary<string, int> _changeIndices = new(StringComparer.Ordinal);
    private readonly HashSet<(string Old, string New, bool IsAnswer)> _compared = [];
    private string[] _place = [];

    private ContractComparer(JsonElement oldContract, JsonElement newContract)
    {
        _old = oldContract;
        _new = newContract;
    }

    /// <summary>
    /// Finds all changes.
    /// </summary>
    public static List<ContractChange> Compare(JsonElement oldContract, JsonElement newContract)
    {
        var comparer = new ContractComparer(oldContract, newContract);
        comparer.CompareContract();
        return comparer._changes;
    }

    private void Add(bool isBreaking, string text)
    {
        // A type can be used in both directions. Keep the breaking use even when the compatible one came first.
        if (_changeIndices.TryGetValue(text, out var index))
        {
            if (isBreaking && !_changes[index].IsBreaking) _changes[index] = new ContractChange(true, text, _place);
            return;
        }

        _changeIndices.Add(text, _changes.Count);
        _changes.Add(new ContractChange(isBreaking, text, _place));
    }

    private void CompareContract()
    {
        var newMethods = _new.GetProperty("methods").EnumerateArray().ToDictionary(GetName, StringComparer.Ordinal);
        CompareMaxAttachments(newMethods);
        foreach (var method in _old.GetProperty("methods").EnumerateArray())
        {
            var name = GetName(method);
            _place = [$"\"name\": \"{name}\""];
            if (newMethods.TryGetValue(name, out var newMethod)) CompareMethod(name, method, newMethod);
            else Add(true, $"the method '{name}' is gone");
            newMethods.Remove(name);
        }

        _place = [];
        foreach (var name in _new.GetProperty("methods").EnumerateArray().Select(GetName).Where(newMethods.ContainsKey)) Add(false, $"the method '{name}' is new");
    }

    private void CompareMaxAttachments(Dictionary<string, JsonElement> newMethods)
    {
        var (oldMaximum, newMaximum) = (GetMaxAttachments(_old), GetMaxAttachments(_new));
        if (oldMaximum == newMaximum) return;

        // An older client refuses an answer with more attachments than its own maximum.
        var larger = newMaximum < oldMaximum ? null : _old.GetProperty("methods").EnumerateArray().Select(GetName).FirstOrDefault(name => newMethods.TryGetValue(name, out var method) && CanAnswerHaveMore(method, oldMaximum));
        Add(newMaximum < oldMaximum || larger is not null, $"MaxAttachments is {newMaximum} and was {oldMaximum}{(larger is null ? "" : $", and an answer of '{larger}' can have more than an older client accepts")}");
    }

    /// <summary>Gets whether an answer of a method in the new contract can have more attachments than a maximum.</summary>
    private bool CanAnswerHaveMore(JsonElement method, int maximum)
    {
        if (!method.TryGetProperty("result", out var result)) return false;
        var count = Count(result.GetProperty("schema"));

        // An answer of a stream can have several values.
        return count > maximum || (count > 0 && HasFlag(method, "x-stream"));

        // No type of a contract contains itself, so this ends.
        long Count(JsonElement schema)
        {
            var type = new TypeUse(schema);
            if (type.Element is { } element) return Count(element) > 0 ? int.MaxValue : 0;
            if (type.Name is null) return 0;
            var definition = GetSchema(_new, type.Name);
            return GetTypeKind(definition) switch
            {
                Attachment or ConnectedObject => 1,
                Object => CountMembers(definition),
                DerivedTypes => definition.GetProperty("oneOf").EnumerateArray().Max(CountMembers),
                _ => 0,
            };
        }

        long CountMembers(JsonElement type) => type.GetProperty("properties").EnumerateObject().Sum(member => Count(member.Value));
    }

    private void CompareMethod(string name, JsonElement oldMethod, JsonElement newMethod)
    {
        var (oldKind, newKind) = (GetKind(oldMethod), GetKind(newMethod));
        if (oldKind != newKind) Add(true, $"the method '{name}' is {newKind} and was {oldKind}");

        var isIdempotent = HasFlag(newMethod, "x-idempotent");
        if (isIdempotent != HasFlag(oldMethod, "x-idempotent")) Add(!isIdempotent, $"the method '{name}' {(isIdempotent ? "has" : "lost")} its [Idempotent]");
        if (GetText(oldMethod, "x-deadline-seconds") != GetText(newMethod, "x-deadline-seconds")) Add(false, $"the method '{name}' has another deadline");

        ComparePermission(name, oldMethod, newMethod);
        CompareParameters(name, oldMethod, newMethod);
        if (oldKind == newKind && oldMethod.TryGetProperty("result", out var oldResult)) CompareUse($"the result of '{name}'", oldResult.GetProperty("schema"), newMethod.GetProperty("result").GetProperty("schema"), isAnswer: true);
    }

    private void ComparePermission(string method, JsonElement oldMethod, JsonElement newMethod)
    {
        var hadPermission = oldMethod.TryGetProperty("x-permission", out var oldPermission);
        var hasPermission = newMethod.TryGetProperty("x-permission", out var newPermission);
        if (!hasPermission)
        {
            if (hadPermission) Add(false, $"the method '{method}' needs no permission any more");
        }
        else if (!hadPermission || GetName(oldPermission) != GetName(newPermission))
        {
            Add(true, $"the method '{method}' needs the permission '{GetName(newPermission)}'{(hadPermission ? $" and not '{GetName(oldPermission)}'" : "")}, which its callers do not have");
        }
        else if (!AreEqual(oldPermission, newPermission, "arguments"))
        {
            Add(false, $"the permission of the method '{method}' has other arguments");
        }
    }

    private void CompareParameters(string method, JsonElement oldMethod, JsonElement newMethod)
    {
        var oldParameters = oldMethod.GetProperty("params").EnumerateArray().ToList();
        var newParameters = newMethod.GetProperty("params").EnumerateArray().ToList();
        var methodPlace = _place;
        var isMoved = false;
        for (var i = 0; i < oldParameters.Count; i++)
        {
            var oldParameter = oldParameters[i];
            var name = GetName(oldParameter);
            var subject = $"the parameter '{name}' of '{method}'";
            _place = [.. methodPlace, $"\"name\": \"{name}\""];
            var index = newParameters.FindIndex(parameter => GetName(parameter) == name);
            if (index < 0)
            {
                Add(true, $"{subject} is gone");
                isMoved = true; // The ones after it are at another position because of it
                continue;
            }

            // Once is enough, the others only follow
            if (index != i && !isMoved)
            {
                Add(true, $"{subject} is at another position, but a client can send the parameters without their names");
                isMoved = true;
            }

            var newParameter = newParameters[index];
            var isRequired = HasFlag(newParameter, "required");
            var (oldSchema, newSchema) = (oldParameter.GetProperty("schema"), newParameter.GetProperty("schema"));
            if (isRequired != HasFlag(oldParameter, "required")) Add(isRequired, isRequired ? $"{subject} lost its default value" : $"{subject} has a default value");
            else CompareDefault(subject, oldSchema, newSchema);
            CompareUse(subject, oldSchema, newSchema, isAnswer: false);
        }

        _place = methodPlace;
        foreach (var parameter in newParameters.Where(parameter => oldParameters.All(oldParameter => GetName(oldParameter) != GetName(parameter))))
        {
            var isRequired = HasFlag(parameter, "required");
            Add(isRequired, $"the parameter '{GetName(parameter)}' of '{method}' is new{(isRequired ? " and has no default value" : "")}");
        }
    }

    private void CompareDefault(string subject, JsonElement oldSchema, JsonElement newSchema)
    {
        if (!AreEqual(oldSchema, newSchema, "default") || !AreEqual(oldSchema, newSchema, "x-default")) Add(false, $"{subject} has another default value");
    }

    /// <summary>Compares the types at one place.</summary>
    private void CompareUse(string subject, JsonElement oldSchema, JsonElement newSchema, bool isAnswer)
    {
        var (oldType, newType) = (new TypeUse(oldSchema), new TypeUse(newSchema));
        if ((oldType.Name is null) != (newType.Name is null) || (oldType.Name is null && oldType.Signature != newType.Signature))
        {
            Add(true, $"{subject} has the type {newType} and had {oldType}");
            return;
        }

        if (oldType.CanBeNull != newType.CanBeNull) Add(newType.CanBeNull == isAnswer, $"{subject} {(newType.CanBeNull ? "can be null and could not" : "cannot be null and could")}");
        if (oldType.Name is not null) CompareTypes(oldType.Name, newType.Name!, isAnswer);
        else if (oldType.Element is { } element) CompareUse(subject + " (its values)", element, newType.Element!.Value, isAnswer);
    }

    /// <summary>Compares two types with names: enums, objects and attachments.</summary>
    private void CompareTypes(string oldName, string newName, bool isAnswer)
    {
        if (!_compared.Add((oldName, newName, isAnswer))) return;
        var place = _place;
        _place = ["\"schemas\": {", $"\"{oldName}\": {{"];
        var (oldType, newType) = (GetSchema(_old, oldName), GetSchema(_new, newName));
        var (oldKind, newKind) = (GetTypeKind(oldType), GetTypeKind(newType));
        if (oldKind != newKind)
        {
            Add(true, $"the type '{newName}' is {newKind} and was {oldKind}");
        }
        else
        {
            if (oldName != newName) Add(oldKind == Attachment, $"the type '{oldName}' is '{newName}' now");
            if (oldKind == Object) CompareMembers(newName, oldType, newType, isAnswer);
            else if (oldKind == DerivedTypes) CompareDerivedTypes(newName, oldType, newType, isAnswer);
            else if (oldKind == ConnectedObject)
            {
                if (!AreEqual(oldType, newType, "x-object")) Add(true, $"the object '{GetText(newType, "x-object")}' was '{GetText(oldType, "x-object")}'");
            }
            else if (oldKind != Attachment)
            {
                CompareValues(newName, GetNames(oldType, oldKind == Enum ? "enum" : "x-flags"), GetNames(newType, oldKind == Enum ? "enum" : "x-flags"), "value", isAnswer);
                if (oldKind == Flags)
                {
                    // Without a named zero, a flags enum uses the JSON number 0. Old readers may not accept that representation.
                    var hasNumericZero = HasNumericZero(newType);
                    if (hasNumericZero != HasNumericZero(oldType))
                        Add(hasNumericZero == isAnswer, $"the enum '{newName}' {(hasNumericZero ? "can contain the number 0 and could not" : "cannot contain the number 0 and could")}");
                }
            }
        }

        _place = place;
    }

    /// <summary>Compares the values of an enum, or the derived types of an object.</summary>
    private void CompareValues(string type, List<string> oldValues, List<string> newValues, string what, bool isAnswer)
    {
        foreach (var value in oldValues.Except(newValues))
            Add(!isAnswer, $"the {what} '{value}' of '{type}' is gone{(isAnswer ? "" : ", and a request can contain it")}");
        foreach (var value in newValues.Except(oldValues))
            Add(isAnswer, $"the {what} '{value}' of '{type}' is new{(isAnswer ? ", and an answer can contain it, which an older client cannot read" : "")}");
    }

    private void CompareDerivedTypes(string type, JsonElement oldType, JsonElement newType, bool isAnswer)
    {
        var oldTypes = GetDerivedTypes(oldType, out var oldDiscriminator);
        var newTypes = GetDerivedTypes(newType, out var newDiscriminator);
        if (oldDiscriminator != newDiscriminator)
        {
            Add(true, $"the discriminator of '{type}' is '{newDiscriminator}' and was '{oldDiscriminator}'");
            return;
        }

        CompareValues(type, [.. oldTypes.Keys], [.. newTypes.Keys], "derived type", isAnswer);
        foreach (var pair in oldTypes)
        {
            if (!newTypes.TryGetValue(pair.Key, out var derived)) continue;
            var (oldTitle, newTitle) = (GetText(pair.Value, "title"), GetText(derived, "title"));
            if (oldTitle != newTitle) Add(false, $"the type '{oldTitle}' is '{newTitle}' now");
            CompareMembers(newTitle ?? type, pair.Value, derived, isAnswer);
        }
    }

    private void CompareMembers(string type, JsonElement oldType, JsonElement newType, bool isAnswer)
    {
        var (oldMembers, newMembers) = (oldType.GetProperty("properties"), newType.GetProperty("properties"));
        var (oldRequired, newRequired) = (GetNames(oldType, "required"), GetNames(newType, "required"));
        var (oldOmitted, newOmitted) = (GetNames(oldType, "x-omitted"), GetNames(newType, "x-omitted"));
        var typePlace = _place;
        foreach (var member in oldMembers.EnumerateObject())
        {
            var name = member.Name;
            var subject = $"the member '{name}' of '{type}'";
            _place = [.. typePlace, $"\"{name}\": {{"];
            if (!newMembers.TryGetProperty(name, out var newMember))
            {
                Add(true, $"{subject} is gone");
                continue;
            }

            if (isAnswer)
            {
                // Not "required", which says less for a type that is also used in requests
                var isOmitted = newOmitted.Contains(name);
                if (isOmitted != oldOmitted.Contains(name)) Add(isOmitted, $"{subject} {(isOmitted ? "can be missing in an answer and was always there" : "is always there in an answer")}");
            }
            else
            {
                var isRequired = newRequired.Contains(name);
                if (isRequired != oldRequired.Contains(name)) Add(isRequired, $"{subject} is {(isRequired ? "required" : "optional")} in a request and was {(isRequired ? "optional" : "required")}");
            }

            CompareDefault(subject, member.Value, newMember);
            CompareUse(subject, member.Value, newMember, isAnswer);
        }

        _place = typePlace;
        foreach (var member in newMembers.EnumerateObject().Where(member => !oldMembers.TryGetProperty(member.Name, out _)))
        {
            var isBreaking = !isAnswer && newRequired.Contains(member.Name);
            Add(isBreaking, $"the member '{member.Name}' of '{type}' is new{(isBreaking ? " and required in a request" : "")}");
        }
    }

    private const string Object = "an object";
    private const string DerivedTypes = "an object with derived types";
    private const string Enum = "an enum";
    private const string Flags = "an enum with [Flags]";
    private const string Attachment = "an attachment";
    private const string ConnectedObject = "an object with a connection of its own";

    private static string GetTypeKind(JsonElement schema) =>
        HasFlag(schema, "x-attachment") ? Attachment :
        schema.TryGetProperty("x-object", out _) ? ConnectedObject :
        schema.TryGetProperty("x-flags", out _) ? Flags :
        schema.TryGetProperty("enum", out _) ? Enum :
        schema.TryGetProperty("oneOf", out _) ? DerivedTypes : Object;

    private static string GetKind(JsonElement method) => HasFlag(method, "x-stream") ? "a stream" : HasFlag(method, "x-one-way") ? "a notification" : "a call";

    private static bool HasNumericZero(JsonElement schema) => schema.TryGetProperty("anyOf", out var alternatives)
        && alternatives.EnumerateArray().Any(static alternative => alternative.TryGetProperty("const", out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number == 0);

    private static JsonElement GetSchema(JsonElement contract, string name) => contract.GetProperty("components").GetProperty("schemas").GetProperty(name);

    /// <summary>Gets the derived types by the JSON of their discriminator, whose name they all share.</summary>
    private static Dictionary<string, JsonElement> GetDerivedTypes(JsonElement schema, out string? discriminator)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        discriminator = null;
        foreach (var derived in schema.GetProperty("oneOf").EnumerateArray())
        {
            var member = derived.GetProperty("properties").EnumerateObject().First(static member => member.Value.TryGetProperty("const", out _));
            discriminator = member.Name;
            result.Add(ToText(member.Value.GetProperty("const")), derived);
        }

        return result;
    }

    private static int GetMaxAttachments(JsonElement contract) => contract.GetProperty("info").TryGetProperty("x-max-attachments", out var value) ? value.GetInt32() : 0;

    private static string GetName(JsonElement value) => value.GetProperty("name").GetString()!;

    private static bool HasFlag(JsonElement value, string name) => value.TryGetProperty(name, out var flag) && flag.ValueKind == JsonValueKind.True;

    private static string? GetText(JsonElement value, string name) => value.TryGetProperty(name, out var text) ? ToText(text) : null;

    private static List<string> GetNames(JsonElement value, string name) => value.TryGetProperty(name, out var names) ? [.. names.EnumerateArray().Select(static item => item.GetString()!)] : [];

    private static bool AreEqual(JsonElement first, JsonElement second, string name) => GetText(first, name) == GetText(second, name);

    /// <summary>Gets JSON as a text that does not depend on white space, or on how a text is escaped.</summary>
    private static string ToText(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : JsonSerializer.Serialize(value);

    /// <summary>
    /// The type of a parameter, a result, a member or a value.
    /// </summary>
    private readonly struct TypeUse
    {
        public TypeUse(JsonElement schema)
        {
            if (schema.TryGetProperty("anyOf", out var types) || schema.TryGetProperty("allOf", out types))
            {
                CanBeNull = types.GetArrayLength() > 1;
                schema = types[0];
            }

            if (schema.TryGetProperty("$ref", out var reference))
            {
                Name = Uri.UnescapeDataString(reference.GetString()!.Substring(SchemaPrefix.Length));
                Signature = Name;
                return;
            }

            var parts = new List<string>();
            foreach (var keyword in schema.EnumerateObject())
            {
                if (keyword.NameEquals("type"))
                {
                    var isArray = keyword.Value.ValueKind == JsonValueKind.Array;
                    CanBeNull = isArray;
                    parts.Insert(0, (isArray ? keyword.Value[0] : keyword.Value).GetString()!);
                }
                else if (keyword.NameEquals("items") || keyword.NameEquals("additionalProperties"))
                {
                    Element = keyword.Value;
                }
                else if (keyword.NameEquals("format") || keyword.NameEquals("pattern") || keyword.NameEquals("contentEncoding") || keyword.NameEquals("minimum") || keyword.NameEquals("maximum"))
                {
                    parts.Add($"{keyword.Name} {ToText(keyword.Value)}");
                }
            }

            Signature = string.Join(", ", parts);
        }

        /// <summary>The name of an enum, an object or an attachment, or null.</summary>
        public string? Name { get; }

        /// <summary>The type and its limits, without the type of its values.</summary>
        public string Signature { get; } = "";

        public bool CanBeNull { get; }

        public JsonElement? Element { get; }

        public override string ToString() => $"'{Signature}'";
    }
}
