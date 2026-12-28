using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tralys.Tasks.Analyzers;

/// <summary>An <c>async ValueTask</c> names the pooling builder or carries <c>[NotPooled]</c>: a method (TTSK0001) and a lambda (TTSK0002).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PooledAsyncAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor Rule = new(
        "TTSK0001",
        "async ValueTask method must use the pooling builder",
        "async method '{0}' returns {1} without the pooling builder; add "
            + "[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder{2}))] "
            + "or mark it [NotPooled]",
        "Tralys.Tasks",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private static readonly DiagnosticDescriptor LambdaRule = new(
        "TTSK0002",
        "async ValueTask lambda must use the pooling builder",
        "async lambda returns {0} without the pooling builder; state its return type and add "
            + "[AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder{1}))], mark it "
            + "[NotPooled], or return Task",
        "Tralys.Tasks",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(Rule, LambdaRule);

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(static start =>
        {
            var valueTask = start.Compilation.GetTypeByMetadataName(
                "System.Threading.Tasks.ValueTask"
            );
            var valueTaskOfT = start.Compilation.GetTypeByMetadataName(
                "System.Threading.Tasks.ValueTask`1"
            );
            var builderAttribute = start.Compilation.GetTypeByMetadataName(
                "System.Runtime.CompilerServices.AsyncMethodBuilderAttribute"
            );
            var notPooled = start.Compilation.GetTypeByMetadataName(
                "Tralys.Tasks.NotPooledAttribute"
            );
            var pooling = start.Compilation.GetTypeByMetadataName(
                "System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder"
            );
            var poolingOfT = start.Compilation.GetTypeByMetadataName(
                "System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder`1"
            );

            if (valueTask is null || valueTaskOfT is null || builderAttribute is null)
                return;

            start.RegisterSyntaxNodeAction(
                nodeContext =>
                    Check(
                        nodeContext,
                        valueTask,
                        valueTaskOfT,
                        builderAttribute,
                        notPooled,
                        pooling,
                        poolingOfT
                    ),
                SyntaxKind.MethodDeclaration,
                SyntaxKind.LocalFunctionStatement
            );

            start.RegisterSyntaxNodeAction(
                nodeContext =>
                    CheckLambda(
                        nodeContext,
                        valueTask,
                        valueTaskOfT,
                        builderAttribute,
                        notPooled,
                        pooling,
                        poolingOfT
                    ),
                SyntaxKind.ParenthesizedLambdaExpression,
                SyntaxKind.SimpleLambdaExpression,
                SyntaxKind.AnonymousMethodExpression
            );
        });
    }

    private static void Check(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol valueTask,
        INamedTypeSymbol valueTaskOfT,
        INamedTypeSymbol builderAttribute,
        INamedTypeSymbol? notPooled,
        INamedTypeSymbol? pooling,
        INamedTypeSymbol? poolingOfT
    )
    {
        var (modifiers, identifier) = context.Node switch
        {
            MethodDeclarationSyntax method => (method.Modifiers, method.Identifier),
            LocalFunctionStatementSyntax local => (local.Modifiers, local.Identifier),
            _ => default,
        };

        if (!modifiers.Any(SyntaxKind.AsyncKeyword))
            return;

        if (context.SemanticModel.GetDeclaredSymbol(context.Node) is not IMethodSymbol symbol)
            return;

        if (ValueTaskArity(symbol, valueTask, valueTaskOfT) is not { } generic)
            return;

        if (IsMarked(symbol, builderAttribute, notPooled, pooling, poolingOfT))
            return;

        context.ReportDiagnostic(
            Diagnostic.Create(
                Rule,
                identifier.GetLocation(),
                symbol.Name,
                symbol.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                generic ? "<>" : ""
            )
        );
    }

    private static bool IsMarked(
        IMethodSymbol symbol,
        INamedTypeSymbol builderAttribute,
        INamedTypeSymbol? notPooled,
        INamedTypeSymbol? pooling,
        INamedTypeSymbol? poolingOfT
    )
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (
                notPooled is not null
                && SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, notPooled)
            )
                return true;

            // The stock builder carries the same attribute, so the type argument is the check.
            if (
                SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, builderAttribute)
                && attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is INamedTypeSymbol named
                && (
                    SymbolEqualityComparer.Default.Equals(named, pooling)
                    || SymbolEqualityComparer.Default.Equals(named.ConstructedFrom, poolingOfT)
                )
            )
                return true;
        }

        return false;
    }

    // Null for any other return type; true for ValueTask<T>.
    private static bool? ValueTaskArity(
        IMethodSymbol symbol,
        INamedTypeSymbol valueTask,
        INamedTypeSymbol valueTaskOfT
    ) =>
        SymbolEqualityComparer.Default.Equals(symbol.ReturnType, valueTask) ? false
        : SymbolEqualityComparer.Default.Equals(
            (symbol.ReturnType as INamedTypeSymbol)?.ConstructedFrom,
            valueTaskOfT
        )
            ? true
        : null;

    private static void CheckLambda(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol valueTask,
        INamedTypeSymbol valueTaskOfT,
        INamedTypeSymbol builderAttribute,
        INamedTypeSymbol? notPooled,
        INamedTypeSymbol? pooling,
        INamedTypeSymbol? poolingOfT
    )
    {
        if (context.SemanticModel.GetSymbolInfo(context.Node).Symbol is not IMethodSymbol symbol)
            return;

        if (!symbol.IsAsync)
            return;

        if (ValueTaskArity(symbol, valueTask, valueTaskOfT) is not { } generic)
            return;

        if (IsMarked(symbol, builderAttribute, notPooled, pooling, poolingOfT))
            return;

        context.ReportDiagnostic(
            Diagnostic.Create(
                LambdaRule,
                context.Node.GetLocation(),
                symbol.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                generic ? "<>" : ""
            )
        );
    }
}
