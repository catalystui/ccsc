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
    
    internal sealed record SourceMethod(IMethodSymbol Symbol, IBlockOperation? Body, string? NativeName);
    
    internal static class SourceCompiler {
        
        private const string NativeAttributes = """
            namespace CCSC {
                [System.AttributeUsage(System.AttributeTargets.Method)]
                internal sealed class NativeImportAttribute : System.Attribute {
                    public NativeImportAttribute(string name) {}
                }
                [System.AttributeUsage(System.AttributeTargets.Method)]
                internal sealed class NativeExportAttribute : System.Attribute {
                    public NativeExportAttribute(string name) {}
                }
            }
            """;

        internal static List<SourceMethod>? Bind(List<(string Path, string Text)> files, TextWriter diagnostics, CancellationToken token) {
            SyntaxTree[] trees = files.Select(f => CSharpSyntaxTree.ParseText(f.Text, path: f.Path, cancellationToken: token)).ToArray();
            SyntaxTree attributes = CSharpSyntaxTree.ParseText(NativeAttributes, cancellationToken: token);
            using Stream metadata = typeof(SourceCompiler).Assembly.GetManifestResourceStream("ccsc.System.Runtime.dll")
                                    ?? throw new CompilationError("error CCSC0001: Missing embedded C# reference metadata.");
            CSharpCompilation compilation = CSharpCompilation.Create("ccsc_input", [ ..trees, attributes ],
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
            
            List<SourceMethod> methods = [ ];
            foreach (SyntaxTree tree in trees) {
                SemanticModel model = compilation.GetSemanticModel(tree);
                CompilationUnitSyntax root = tree.GetCompilationUnitRoot(token);
                if (root.AttributeLists.Count != 0) {
                    throw CompilationError.At(root.AttributeLists[0], "Assembly attributes are unsupported.");
                }
                foreach (MemberDeclarationSyntax member in root.Members) {
                    Visit(member, model);
                }
            }
            if (methods.Count == 0) {
                throw CompilationError.At(trees[0].GetRoot(token), "Expected at least one static method.");
            }
            return methods;

            void Visit(MemberDeclarationSyntax member, SemanticModel model) {
                token.ThrowIfCancellationRequested();
                switch (member) {
                    case BaseNamespaceDeclarationSyntax ns:
                        foreach (MemberDeclarationSyntax child in ns.Members) {
                            Visit(child, model);
                        }
                        break;
                    case ClassDeclarationSyntax { TypeParameterList: null, BaseList: null, ParameterList: null, AttributeLists.Count: 0 } type:
                        foreach (MemberDeclarationSyntax child in type.Members) {
                            Visit(child, model);
                        }
                        break;
                    case MethodDeclarationSyntax method:
                        methods.Add(BindMethod(method, model, token));
                        break;
                    default:
                        throw CompilationError.At(member, $"Unsupported declaration '{member.Kind()}'.");
                }
            }
        }
        
        private static SourceMethod BindMethod(MethodDeclarationSyntax method, SemanticModel model, CancellationToken token) {
            IMethodSymbol symbol = model.GetDeclaredSymbol(method, token)!;
            if (!symbol.IsStatic || symbol.IsGenericMethod || symbol.IsAsync || symbol.IsVararg
                || symbol.ReturnsByRef || symbol.ReturnsByRefReadonly || symbol.GetReturnTypeAttributes().Length != 0
                || method.Modifiers.Any(SyntaxKind.PartialKeyword)
                || method.ParameterList.Parameters.Any(p => p.Modifiers.Count != 0 || p.AttributeLists.Count != 0 || p.Default != null)) {
                throw CompilationError.At(method, "Expected a non-generic static method with ordinary by-value parameters.");
            }
            string? nativeName = null;
            bool import = false;
            foreach (AttributeData attribute in symbol.GetAttributes()) {
                import = SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, model.Compilation.GetTypeByMetadataName("CCSC.NativeImportAttribute"));
                if (nativeName != null || (!import && !SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
                    model.Compilation.GetTypeByMetadataName("CCSC.NativeExportAttribute")))) {
                    throw CompilationError.At(method, "Expected at most one native import or export attribute.");
                }
                if (attribute.ConstructorArguments is not [{ Value: string name }] || name.Length == 0 ||
                    char.IsAsciiDigit(name[0]) || name.Any(c => c != '_' && !char.IsAsciiLetterOrDigit(c))) {
                    throw CompilationError.At(method, "Expected a native symbol name that is an ASCII C identifier.");
                }
                nativeName = name;
            }
            if (symbol.IsExtern != import) {
                throw CompilationError.At(method, "NativeImport requires a static extern method, and every extern method needs NativeImport.");
            }
            if (import) {
                return new(symbol, null, nativeName);
            }
            if (model.GetOperation(method, token) is not IMethodBodyOperation body ||
                (body.BlockBody ?? body.ExpressionBody) is not IBlockOperation block) {
                throw CompilationError.At(method, "Expected a method body.");
            }
            return new(symbol, block, nativeName);
        }
        
    }
    
}
