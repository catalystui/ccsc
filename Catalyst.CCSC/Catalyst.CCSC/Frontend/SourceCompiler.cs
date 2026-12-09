using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Catalyst.CCSC.Frontend {

    internal sealed class CompilationError(string message) : Exception(message) {

        internal static CompilationError At(SyntaxNode node, string message) {
            FileLinePositionSpan span = node.GetLocation().GetMappedLineSpan();
            return new($"{span.Path}({span.StartLinePosition.Line + 1},{span.StartLinePosition.Character + 1}): error CCSC1001: {message}");
        }

    }

    internal sealed record SourceMethod(IMethodSymbol Symbol, IOperation? ReturnValue);

    internal static class SourceCompiler {

        internal static List<SourceMethod>? Bind(string path, string source, TextWriter diagnostics, CancellationToken token) {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(source, path: path, cancellationToken: token);
            using Stream metadata = typeof(SourceCompiler).Assembly.GetManifestResourceStream("ccsc.System.Runtime.dll")
                                    ?? throw new CompilationError("error CCSC0001: Missing embedded C# reference metadata.");
            CSharpCompilation compilation = CSharpCompilation.Create("ccsc_input", [ tree ],
                [ MetadataReference.CreateFromStream(metadata) ], new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            bool failed = false;
            foreach (Diagnostic diagnostic in compilation.GetDiagnostics(token)) {
                if (diagnostic.Severity < DiagnosticSeverity.Warning) {
                    continue;
                }
                diagnostics.WriteLine(diagnostic);
                failed |= diagnostic.Severity == DiagnosticSeverity.Error;
            }
            if (failed) {
                return null;
            }

            SemanticModel model = compilation.GetSemanticModel(tree);
            List<SourceMethod> methods = [ ];
            HashSet<string> names = new(StringComparer.Ordinal);
            CompilationUnitSyntax root = tree.GetCompilationUnitRoot(token);
            if (root.AttributeLists.Count != 0) {
                throw CompilationError.At(root.AttributeLists[0], "Assembly attributes are unsupported.");
            }
            foreach (MemberDeclarationSyntax member in root.Members) {
                Visit(member);
            }
            if (methods.Count == 0) {
                throw CompilationError.At(root, "Expected at least one static method.");
            }
            return methods;

            void Visit(MemberDeclarationSyntax member) {
                token.ThrowIfCancellationRequested();
                switch (member) {
                    case BaseNamespaceDeclarationSyntax ns:
                        foreach (MemberDeclarationSyntax child in ns.Members) {
                            Visit(child);
                        }
                        break;
                    case ClassDeclarationSyntax { TypeParameterList: null, BaseList: null, ParameterList: null, AttributeLists.Count: 0 } type:
                        foreach (MemberDeclarationSyntax child in type.Members) {
                            Visit(child);
                        }
                        break;
                    case MethodDeclarationSyntax method:
                        SourceMethod bound = BindMethod(method, model, token);
                        if (!names.Add(bound.Symbol.Name)) {
                            throw CompilationError.At(method, $"Duplicate native symbol '{bound.Symbol.Name}'. Overloads are unsupported.");
                        }
                        methods.Add(bound);
                        break;
                    default:
                        throw CompilationError.At(member, $"Unsupported declaration '{member.Kind()}'.");
                }
            }
        }

        private static SourceMethod BindMethod(MethodDeclarationSyntax method, SemanticModel model, CancellationToken token) {
            IMethodSymbol symbol = model.GetDeclaredSymbol(method, token)!;
            if (!symbol.IsStatic || symbol.IsGenericMethod || symbol.IsAsync || symbol.IsExtern || symbol.IsVararg
                || symbol.ReturnsByRef || symbol.ReturnsByRefReadonly || method.AttributeLists.Count != 0
                || method.Modifiers.Any(SyntaxKind.PartialKeyword)
                || method.ParameterList.Parameters.Any(p => p.Modifiers.Count != 0 || p.AttributeLists.Count != 0 || p.Default != null)) {
                throw CompilationError.At(method, "Expected a non-generic static method with ordinary by-value parameters.");
            }
            ExpressionSyntax? expression = method.ExpressionBody?.Expression;
            if (expression == null) {
                if (method.Body == null) {
                    throw CompilationError.At(method, "Expected a method body.");
                }
                if (method.Body.Statements is [ReturnStatementSyntax ret]) {
                    expression = ret.Expression;
                } else if (method.Body.Statements.Count != 0) {
                    throw CompilationError.At(method.Body, "Only a single return statement or an empty void body is supported.");
                }
            }
            // The bound return includes the implicit conversion to the declared result type.
            IOperation? value = null;
            if (expression != null) {
                IMethodBodyOperation body = (IMethodBodyOperation) model.GetOperation(method, token)!;
                IBlockOperation block = (body.BlockBody ?? body.ExpressionBody)!;
                value = block.Operations.OfType<IReturnOperation>().FirstOrDefault()?.ReturnedValue;
                if (value == null) {
                    throw CompilationError.At(expression, "Unsupported return expression.");
                }
            }
            return new(symbol, value);
        }

    }

}
