// Copyright (c) Alexandre Mutel. All rights reserved.
// Licensed under the BSD-Clause 2 license.
// See license.txt file in the project root for full license information.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace XenoAtom.JsonRpc.Generators;

/// <summary>
/// Checks the classes that derive from <c>[JsonRpcContract]</c>, <c>[JsonRpcSchema]</c> and <c>[JsonRpcPermission]</c>, and the properties with a <c>[JsonRpcSchemaKeyword]</c>. The generator reads the arguments where such an attribute is used, and cannot run its constructor.
/// So a constructor that changes a value would have no effect. This is an error at the class, because a contract in another project only sees the compiled attribute.
/// </summary>
internal static class AttributeChecker
{
    private const string Suffix = "Attribute";

    /// <summary>
    /// Finds the classes that can be an attribute by their name or by the one of their base. To ask for the symbol of each class with a base would take more than 20 µs for each of them after every edit.
    /// So the only one that is missed has another name, and an alias for its base or its base in another part.
    /// </summary>
    public static bool IsCandidate(SyntaxNode node, CancellationToken cancellationToken) =>
        node is ClassDeclarationSyntax type && (HasSuffix(type.Identifier) || (type.BaseList?.Types.FirstOrDefault()?.Type is { } first && HasSuffix(GetName(first))));

    private static bool HasSuffix(SyntaxToken name) => name.ValueText.EndsWith(Suffix, StringComparison.Ordinal);

    private static SyntaxToken GetName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier,
        AliasQualifiedNameSyntax qualified => qualified.Name.Identifier,
        SimpleNameSyntax name => name.Identifier,
        _ => default,
    };

    /// <summary>Checks the constructors in one declaration of a class.</summary>
    public static EquatableArray<DiagnosticModel> Check(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        var model = context.SemanticModel;
        var declaration = (ClassDeclarationSyntax)context.Node;
        var baseType = model.GetDeclaredSymbol(declaration, cancellationToken)?.BaseType;
        var isContract = Attributes.IsOrDerivesFrom(baseType, Attributes.Library, "JsonRpcContractAttribute");
        var hasName = isContract || Attributes.IsOrDerivesFrom(baseType, Attributes.Library, "JsonRpcPermissionAttribute") || Attributes.IsOrDerivesFrom(baseType, Attributes.Library, "JsonRpcSchemaAttribute");
        if (!hasName && !Attributes.IsOrDerivesFrom(baseType, "System", "Attribute")) return default;

        var diagnostics = new DiagnosticBag();
        foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>().Where(static property => property is { AttributeLists.Count: > 0, Initializer: not null }))
        {
            if (model.GetDeclaredSymbol(property, cancellationToken) is { } symbol && IsKeyword(symbol))
                diagnostics.Report(Diagnostics.KeywordWithInitialValue, property.Initializer!.GetLocation(), symbol.Name, declaration.Identifier.ValueText);
        }

        if (hasName && declaration.ParameterList is { } parameters)
        {
            var call = declaration.BaseList?.Types.FirstOrDefault() as PrimaryConstructorBaseTypeSyntax;
            CheckArguments(parameters, call?.ArgumentList, call is null ? null : model.GetSymbolInfo(call, cancellationToken).Symbol);
        }

        foreach (var constructor in declaration.Members.OfType<ConstructorDeclarationSyntax>())
        {
            var call = constructor.Initializer;
            if (hasName) CheckArguments(constructor.ParameterList, call?.ArgumentList, call is null ? null : model.GetSymbolInfo(call, cancellationToken).Symbol);
            foreach (var node in constructor.DescendantNodes())
            {
                var target = node switch
                {
                    AssignmentExpressionSyntax assignment => assignment.Left,
                    PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } change => change.Operand,
                    PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } change => change.Operand,
                    _ => null,
                };
                if (target is not null && model.GetSymbolInfo(target, cancellationToken).Symbol is IPropertySymbol property &&
                    (Attributes.Is(property.ContainingType, Attributes.Library, "JsonRpcContractAttribute") || Attributes.Is(property.ContainingType, Attributes.Library, "JsonRpcSchemaAttribute") || IsKeyword(property)))
                {
                    diagnostics.Report(Diagnostics.PropertySetInConstructor, node.GetLocation(), declaration.Identifier.ValueText, property.Name);
                }
            }
        }

        return diagnostics.ToArray();

        void CheckArguments(ParameterListSyntax parameters, ArgumentListSyntax? arguments, ISymbol? called)
        {
            // The compiler reports a call that it does not understand, and a missing one when the base has no constructor without parameters.
            if (called is null && (arguments is not null || !baseType!.InstanceConstructors.Any(static constructor => constructor.Parameters.IsEmpty))) return;
            foreach (var parameter in parameters.Parameters)
            {
                var name = parameter.Identifier.ValueText;
                if (name != "name" && !(name == "version" && isContract)) continue;
                var argument = FindArgument(arguments, called as IMethodSymbol, name);
                if (argument is not null && IsParameter(argument.Expression, name)) continue;
                diagnostics.Report(Diagnostics.ChangedArgument, (argument ?? (SyntaxNode)parameter).GetLocation(), declaration.Identifier.ValueText, name);
            }
        }
    }

    /// <summary>Gets whether the generator writes a property into a schema.</summary>
    private static bool IsKeyword(IPropertySymbol property) => property.GetAttributes().Any(static attribute => Attributes.Is(attribute.AttributeClass, Attributes.Library, "JsonRpcSchemaKeywordAttribute"));

    /// <summary>Finds the argument for the parameter of the base with this name. The generator reads the parameter of a derived attribute in its place.</summary>
    private static ArgumentSyntax? FindArgument(ArgumentListSyntax? arguments, IMethodSymbol? called, string name)
    {
        if (arguments is null || called is null) return null;
        for (var i = 0; i < arguments.Arguments.Count; i++)
        {
            var argument = arguments.Arguments[i];
            var parameter = argument.NameColon is { } colon ? colon.Name.Identifier.ValueText : i < called.Parameters.Length ? called.Parameters[i].Name : null;
            if (parameter == name) return argument;
        }

        return null;
    }

    /// <summary>Checks whether an argument is a parameter of the constructor as it is. A cast is possible, for example of an enum with the versions.</summary>
    private static bool IsParameter(ExpressionSyntax expression, string name) => expression switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText == name,
        ParenthesizedExpressionSyntax parentheses => IsParameter(parentheses.Expression, name),
        CastExpressionSyntax cast => IsParameter(cast.Expression, name),
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppression => IsParameter(suppression.Operand, name),
        _ => false,
    };
}
