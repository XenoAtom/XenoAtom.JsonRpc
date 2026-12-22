// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Reads an interface with a <c>[JsonRpcContract]</c>, or with an attribute that derives from it.
/// </summary>
internal sealed class ContractParser
{
    private const int MaxParameters = 32;

    private readonly INamedTypeSymbol _contract;
    private readonly AttributeData _attribute;
    private readonly Compilation _compilation;
    private readonly CancellationToken _cancellationToken;
    private readonly DiagnosticBag _diagnostics = new();
    private readonly List<ITypeSymbol> _contextTypes = [];
    private readonly string _name;
    private readonly int _version;
    private readonly int _minor;
    private readonly int _maxAttachments;
    private readonly string _wireName;
    private readonly TypeChecker _types;

    private ContractParser(INamedTypeSymbol contract, AttributeData attribute, Compilation compilation, CancellationToken cancellationToken)
    {
        _contract = contract;
        _attribute = attribute;
        _compilation = compilation;
        _cancellationToken = cancellationToken;
        _name = ReadArgument(attribute, "name", contract) as string ?? "";
        _version = ReadArgument(attribute, "version", contract) as int? ?? 0;
        _minor = Attributes.GetProperty(attribute, "Minor") as int? ?? 0;
        _maxAttachments = Attributes.GetProperty(attribute, "MaxAttachments") as int? ?? 0;
        _wireName = _version >= 2 ? $"{_name}.v{_version}" : _name;
        _types = new TypeChecker(compilation, _name, _maxAttachments, _diagnostics, cancellationToken);
    }

    /// <summary>
    /// Reads the interface of a declaration.
    /// </summary>
    /// <returns>The contract or its errors, or null when this declaration has no attribute of a contract.</returns>
    public static ContractResult? Parse(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        if (context.SemanticModel.GetDeclaredSymbol(context.Node, cancellationToken) is not INamedTypeSymbol contract) return null;

        // The compiler reports an attribute without a constructor, for example while its arguments are typed.
        var attributes = Attributes.FindAll(contract, "JsonRpcContractAttribute").ToArray();
        if (attributes.Length == 0 || attributes[0].AttributeConstructor is null) return null;

        // A partial interface has several declarations, and only one of them is read.
        if (attributes[0].ApplicationSyntaxReference is not { } reference || reference.SyntaxTree != context.Node.SyntaxTree || !context.Node.Span.Contains(reference.Span)) return null;

        var parser = new ContractParser(contract, attributes[0], context.SemanticModel.Compilation, cancellationToken);
        if (attributes.Length > 1) parser.ReportContract("it has more than one attribute that makes it a contract");
        return parser.Parse();
    }

    private ContractResult Parse()
    {
        CheckContract();
        var methods = new List<MethodModel>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in _contract.GetMembers())
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _diagnostics.Fallback = member.Locations.FirstOrDefault(static location => location.IsInSource);
            if (member is IPropertySymbol) Report(member, "a property is not a call, use a method");
            else if (member is IEventSymbol) Report(member, "an event is not a call, use a method that returns IAsyncEnumerable");
            else if (member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion }) Report(member, "an operator is not a call");
            else if (member is IMethodSymbol { MethodKind: MethodKind.Ordinary } method && ParseMethod(method, names) is { } model) methods.Add(model);
        }

        _diagnostics.Fallback = null;
        var context = _contextTypes.Count == 0 ? null : new ContextChecker(_compilation, _name, _attribute, _diagnostics).Check(_contextTypes, _types.HasEnumWithoutConverter);
        if (_diagnostics.Count > 0) return new ContractResult(null, _diagnostics.ToArray());

        var code = TypeChecker.GetCode(_contract);
        var contract = new ContractModel
        {
            Interface = code,
            InterfaceName = _contract.Name,
            FileName = code.Replace("global::", "").Replace("@", "") + ".g.cs",
            Name = _name,
            WireName = _wireName,
            Version = _version,
            Minor = _minor,
            MaxAttachments = _maxAttachments,
            JsonContext = context,
            Documentation = Documentation.Of(_contract, _cancellationToken).Summary,
            Methods = methods.ToEquatableArray(),
            Types = _types.GetDefinitions(methods.SelectMany(static method => method.Parameters).Select(static parameter => parameter.Type), methods.Select(static method => method.Result).OfType<TypeReference>()),
        };
        return new ContractResult(contract, default);
    }

    private void ReportContract(string reason) => _diagnostics.Report(Diagnostics.InvalidContract, _contract, _contract.Name, reason);

    private void Report(ISymbol symbol, string reason) => _diagnostics.Report(Diagnostics.UnsupportedMember, symbol, symbol.Name, reason);

    private object? ReadArgument(AttributeData attribute, string parameter, ISymbol owner)
    {
        if (!Attributes.TryGetArgument(attribute, parameter, out var value)) _diagnostics.Report(Diagnostics.UnreadableAttribute, Attributes.GetLocation(attribute) ?? owner.Locations.FirstOrDefault(), attribute.AttributeClass?.Name ?? "", parameter);
        return value;
    }

    private void CheckContract()
    {
        var location = Attributes.GetLocation(_attribute);
        // An attribute without these parameters is already an error.
        if (_diagnostics.Count == 0)
        {
            if (!Names.IsWireName(_name)) _diagnostics.Report(Diagnostics.InvalidName, location, _name, "contract");
            if (_version < 1 || _minor < 0) _diagnostics.Report(Diagnostics.InvalidVersion, location, Literals.ToText(_version), Literals.ToText(_minor), _name);
        }

        if (_maxAttachments < 0) ReportContract("MaxAttachments cannot be below 0");
        if (_contract.IsGenericType) ReportContract("it cannot be generic, or be inside of a generic type");
        if (!_contract.Interfaces.IsEmpty) ReportContract("it cannot have a base interface");
        for (INamedTypeSymbol? type = _contract; type is not null; type = type.ContainingType)
        {
            if (type.IsFileLocal || type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                ReportContract("it and the types around it must be public or internal");
                break;
            }
        }
    }

    private MethodModel? ParseMethod(IMethodSymbol method, HashSet<string> names)
    {
        if (method.IsStatic || !method.IsAbstract || method.DeclaredAccessibility != Accessibility.Public)
        {
            Report(method, "a method must be public, and not be static or have a body");
            return null;
        }

        if (method.IsGenericMethod) Report(method, "a method cannot be generic");
        if (method.IsVararg) Report(method, "a method cannot have __arglist");
        var shortName = Names.ToWireName(method.Name);
        if (!Names.IsWireName(shortName)) _diagnostics.Report(Diagnostics.InvalidName, method, shortName, "method");
        else if (!names.Add(shortName)) _diagnostics.Report(Diagnostics.DuplicateMethod, method, shortName);

        var documentation = Documentation.Of(method, _cancellationToken);
        var parameters = ParseParameters(method, documentation);
        var isOneWay = Attributes.FindAll(method, "OneWayAttribute").Any();
        var kind = GetReturnKind(method, out var resultType);
        TypeReference? result = null;
        if (kind is null)
        {
            Report(method, "a method must return Task, Task<T>, ValueTask, ValueTask<T> or IAsyncEnumerable<T>");
        }
        else if (resultType is not null)
        {
            if (isOneWay) _diagnostics.Report(Diagnostics.OneWayWithResult, method, method.Name);
            result = CheckType(resultType, method);
        }

        return new MethodModel
        {
            Name = method.Name,
            ShortWireName = shortName,
            WireName = $"{_wireName}/{shortName}",
            Return = kind ?? default,
            Result = result,
            Parameters = parameters.ToEquatableArray(),
            Permission = ParsePermission(method),
            IsOneWay = isOneWay,
            IsIdempotent = Attributes.FindAll(method, "IdempotentAttribute").Any(),
            Deadline = ParseDeadline(method),
            Documentation = documentation.Summary,
            ResultDocumentation = documentation.Returns,
        };
    }

    private List<ParameterModel> ParseParameters(IMethodSymbol method, Documentation documentation)
    {
        var result = new List<ParameterModel>();
        var last = method.Parameters.Length - 1;
        if (last < 0 || !IsCancellationToken(method.Parameters[last])) _diagnostics.Report(Diagnostics.CancellationToken, method, method.Name);
        if (last > MaxParameters) Report(method, $"a method cannot have more than {MaxParameters} parameters and the CancellationToken");
        for (var i = 0; i <= last; i++)
        {
            var parameter = method.Parameters[i];
            if (parameter.RefKind != RefKind.None) Report(parameter, "a parameter cannot be ref, out or in");
            if (IsCancellationToken(parameter))
            {
                if (i != last) _diagnostics.Report(Diagnostics.CancellationToken, parameter, method.Name);
                continue;
            }

            if (CheckType(parameter.Type, parameter) is not { } type) continue;
            if (parameter is { HasExplicitDefaultValue: true, ExplicitDefaultValue: null } && type is { IsValueType: false, CanBeNull: false })
            {
                Report(parameter, "its default value is null, so its type needs a '?'");
                continue;
            }

            var defaultValue = parameter.HasExplicitDefaultValue ? Literals.GetDefault(parameter, type) : null;
            if (type.Shape == TypeShape.Enum && defaultValue is { Json: null }) Report(parameter, "the enum does not have its default value, so JSON has no text for it");
            result.Add(new ParameterModel(parameter.Name, type, defaultValue, documentation.GetParameter(parameter.Name)));
        }

        return result;
    }

    private static bool IsCancellationToken(IParameterSymbol parameter) => Attributes.Is(parameter.Type, "System.Threading", "CancellationToken");

    /// <summary>Checks the type of a parameter or of a result, and remembers it when it needs the context.</summary>
    private TypeReference? CheckType(ITypeSymbol type, ISymbol owner)
    {
        var result = _types.Check(type, owner);
        if (result is not { IsSimple: false } || result.Shape == TypeShape.Attachment) return result;

        // The generated code handles null itself, so the context needs only the type inside of a Nullable<T>.
        var contextType = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
        if (!_contextTypes.Contains(contextType, SymbolEqualityComparer.Default)) _contextTypes.Add(contextType);
        return result;
    }

    private static ReturnKind? GetReturnKind(IMethodSymbol method, out ITypeSymbol? result)
    {
        result = null;
        if (method.ReturnsByRef || method.ReturnsByRefReadonly || method.ReturnType is not INamedTypeSymbol type) return null;
        if (Attributes.Is(type, "System.Threading.Tasks", "Task")) return ReturnKind.Task;
        if (Attributes.Is(type, "System.Threading.Tasks", "ValueTask")) return ReturnKind.ValueTask;
        ReturnKind? kind =
            Attributes.Is(type, "System.Threading.Tasks", "Task`1") ? ReturnKind.TaskWithResult :
            Attributes.Is(type, "System.Threading.Tasks", "ValueTask`1") ? ReturnKind.ValueTaskWithResult :
            Attributes.Is(type, "System.Collections.Generic", "IAsyncEnumerable`1") ? ReturnKind.Stream : null;
        if (kind is not null) result = type.TypeArguments[0];
        return kind;
    }

    private PermissionModel? ParsePermission(IMethodSymbol method)
    {
        var attributes = Attributes.FindAll(method, "JsonRpcPermissionAttribute").ToArray();
        if (attributes.Length == 0 || attributes[0].AttributeConstructor is not { } constructor) return null;
        if (attributes.Length > 1) Report(method, "a method can only have one permission");

        var attribute = attributes[0];
        var errors = _diagnostics.Count;
        var name = ReadArgument(attribute, "name", method) as string ?? "";
        if (_diagnostics.Count > errors) return null;
        if (!Names.IsWireName(name))
        {
            _diagnostics.Report(Diagnostics.InvalidName, Attributes.GetLocation(attribute), name, "permission");
            return null;
        }

        var arguments = new List<ArgumentModel>();
        for (var i = 0; i < constructor.Parameters.Length && i < attribute.ConstructorArguments.Length; i++)
        {
            if (constructor.Parameters[i].Name != "name") arguments.Add(new ArgumentModel(constructor.Parameters[i].Name, Literals.ToJson(attribute.ConstructorArguments[i])));
        }

        foreach (var argument in attribute.NamedArguments) arguments.Add(new ArgumentModel(Names.ToCamelCase(argument.Key), Literals.ToJson(argument.Value)));

        // A permission belongs to the contract and not to its version.
        return new PermissionModel($"{_name}/{name}", arguments.ToEquatableArray());
    }

    private double? ParseDeadline(IMethodSymbol method)
    {
        if (Attributes.FindAll(method, "DeadlineAttribute").FirstOrDefault() is not { AttributeConstructor: not null } attribute) return null;
        var seconds = Attributes.GetArgument(attribute, 0) as double? ?? 0;
        if (seconds >= 1.0 / TimeSpan.TicksPerSecond && seconds < TimeSpan.MaxValue.TotalSeconds) return seconds;
        Report(method, "the time of [Deadline] must be more than 0 seconds, and fit into a TimeSpan");
        return null;
    }
}
