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
    
    // A fixed site can use frame storage only if successive evaluations cannot both remain live.
    // Internal object parameters borrow for the call. A fresh result belongs to the caller.
    internal sealed class ObjectPlan {
        internal readonly List<IOperation> FrameSites = [];
        internal readonly HashSet<IOperation> CallerSites = [];
        internal readonly Dictionary<ILocalSymbol, HashSet<IFieldSymbol>> Scalars = new(SymbolEqualityComparer.Default);

        // A by-value result may borrow when every return selects an incoming reference or
        // immutable static object. Rebinding a parameter invalidates its incoming provenance.
        internal static bool ReturnsBorrowed(SourceMethod method) {
            if (!SourceCompiler.IsObject(method.Symbol.ReturnType) || method.Body == null) {
                return false;
            }
            HashSet<IParameterSymbol> rebound = new(SymbolEqualityComparer.Default);
            List<IReturnOperation> returns = [];
            foreach (IOperation op in method.Body.Descendants()) {
                if (op is ISimpleAssignmentOperation assignment && Unwrap(assignment.Target) is IParameterReferenceOperation parameter) {
                    rebound.Add(parameter.Parameter);
                } else if (op is IReturnOperation ret) {
                    returns.Add(ret);
                }
            }
            return returns.Count != 0 && returns.All(ret => ret.ReturnedValue != null && Borrowed(ret.ReturnedValue));

            bool Borrowed(IOperation value) {
                return Unwrap(value) switch {
                    IParameterReferenceOperation p => p.Parameter.RefKind == RefKind.None && !rebound.Contains(p.Parameter),
                    IFieldReferenceOperation { Field.IsStatic: true, Field.IsReadOnly: true } => true,
                    IConditionalOperation { IsRef: false, WhenFalse: { } other } choice => Borrowed(choice.WhenTrue) && Borrowed(other),
                    _ => false
                };
            }
        }

        internal static ObjectPlan Analyze(SourceMethod method, HashSet<IMethodSymbol> borrowedResults) {
            ObjectPlan plan = new();
            if (method.Body == null) {
                return plan;
            }
            List<IOperation> operations = method.Body.Descendants().ToList();
            foreach (IOperation op in operations) {
                if (op is IAnonymousFunctionOperation or ILocalFunctionOperation) {
                    throw CompilationError.At(op.Syntax, "Nested executable bodies and closure capture are unsupported.");
                }
                if (op is IVariableDeclaratorOperation { Symbol.RefKind: RefKind.None } variable &&
                    variable.GetVariableInitializer()?.Value is IObjectCreationOperation && SourceCompiler.IsObject(variable.Symbol.Type)) {
                    plan.Scalars.Add(variable.Symbol, new(SymbolEqualityComparer.Default));
                }
            }
            foreach (IOperation op in operations) {
                if (op is ILocalReferenceOperation local && plan.Scalars.TryGetValue(local.Local, out HashSet<IFieldSymbol>? fields)) {
                    if (op.Parent is IFieldReferenceOperation field && field.Instance == op) {
                        fields.Add(field.Field);
                    } else {
                        plan.Scalars.Remove(local.Local);
                    }
                }
            }

            if (SourceCompiler.IsObject(method.Symbol.ReturnType) && !borrowedResults.Contains(method.Symbol)) {
                plan.SelectResultStorage(operations, borrowedResults);
            }

            HashSet<ILoopOperation> repeated = [];
            foreach (IOperation op in operations) {
                if (op is IVariableDeclaratorOperation variable && SourceCompiler.IsObject(variable.Symbol.Type) && variable.Symbol.RefKind != RefKind.None) {
                    throw CompilationError.At(op.Syntax, "By-reference object bindings are unsupported.");
                }
                if (!SourceCompiler.IsObject(op.Type)) {
                    continue;
                }
                switch (op) {
                    case IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true, Arguments.Length: 0 } creation:
                        if (creation.Initializer != null && creation.Initializer.Initializers.Any(i => i is not ISimpleAssignmentOperation { Target: IFieldReferenceOperation { Field.IsStatic: false, Instance: IInstanceReferenceOperation } })) {
                            throw CompilationError.At(op.Syntax, "Only primitive field assignments are supported in object initializers.");
                        }
                        if (op.Parent is IExpressionStatementOperation || op.Parent is IVariableInitializerOperation { Parent: IVariableDeclaratorOperation v } && plan.Scalars.ContainsKey(v.Symbol)) {
                            continue;
                        }
                        break;
                    case IInvocationOperation borrow when borrowedResults.Contains(borrow.TargetMethod):
                        continue;
                    case IInvocationOperation:
                        break;
                    case ILocalReferenceOperation or IParameterReferenceOperation or IInstanceReferenceOperation or IFieldReferenceOperation { Field.IsStatic: true, Field.IsReadOnly: true }:
                    case IParenthesizedOperation or IConditionalOperation { IsRef: false } or ISimpleAssignmentOperation { IsRef: false }:
                    case IObjectOrCollectionInitializerOperation:
                        continue;
                    default:
                        throw CompilationError.At(op.Syntax, "Unsupported object reference, construction, or conversion.");
                }
                if (!plan.CallerSites.Contains(op)) {
                    plan.FrameSites.Add(op);
                }
                for (IOperation? parent = op.Parent; parent != null; parent = parent.Parent) {
                    if (parent is ILoopOperation loop) {
                        repeated.Add(loop);
                    }
                }
            }
            foreach (ILoopOperation loop in repeated) {
                // The only possible sinks are by-value bindings. Reference fields, byrefs, capturing
                // callees and returning frame-owned references as borrows are excluded.
                foreach (ISimpleAssignmentOperation assignment in loop.Descendants().OfType<ISimpleAssignmentOperation>()) {
                    if (SourceCompiler.IsObject(assignment.Target.Type) &&
                        !(assignment.Target is ILocalReferenceOperation target && loop.Body.Syntax.Span.Contains(target.Local.DeclaringSyntaxReferences[0].Span))) {
                        throw CompilationError.At(assignment.Syntax, "A loop-carried object alias may outlive its storage site. Heap storage is unsupported.");
                    }
                }
            }
            return plan;
        }

        private void SelectResultStorage(List<IOperation> operations, HashSet<IMethodSymbol> borrowedResults) {
            Dictionary<ILocalSymbol, IOperation> origins = new(SymbolEqualityComparer.Default);
            foreach (IVariableDeclaratorOperation variable in operations.OfType<IVariableDeclaratorOperation>()) {
                if (SourceCompiler.IsObject(variable.Symbol.Type) && variable.GetVariableInitializer() is { } initializer) {
                    origins.Add(variable.Symbol, initializer.Value);
                }
            }
            foreach (ISimpleAssignmentOperation assignment in operations.OfType<ISimpleAssignmentOperation>()) {
                if (Unwrap(assignment.Target) is ILocalReferenceOperation target) {
                    origins.Remove(target.Local);
                }
            }

            bool returnedLocal = false;
            foreach (IReturnOperation ret in operations.OfType<IReturnOperation>()) {
                IOperation result = Unwrap(ret.ReturnedValue!);
                while (result is ILocalReferenceOperation local && origins.TryGetValue(local.Local, out IOperation? origin)) {
                    returnedLocal = true;
                    result = Unwrap(origin);
                }
                if (result is not (IObjectCreationOperation or IInvocationOperation) || result is IInvocationOperation call && borrowedResults.Contains(call.TargetMethod)) {
                    throw CompilationError.At(ret.Syntax, "This result is neither a proven borrow nor a proven fresh origin for caller storage.");
                }
                CallerSites.Add(result);
            }
            // Two live objects cannot be constructed into the same destination. Distinct direct
            // returns are mutually exclusive, but a returned local can be live before the branch.
            if (returnedLocal && CallerSites.Count != 1) {
                throw CompilationError.At(CallerSites.First().Syntax, "Multiple potentially live object results cannot share caller storage.");
            }
        }

        private static IOperation Unwrap(IOperation op) {
            while (op is IParenthesizedOperation parentheses) {
                op = parentheses.Operand;
            }
            return op;
        }
    }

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
            SyntaxTree[] trees = files.Select(f => ParseUnsafe(f.Path, f.Text, token)).ToArray();
            SyntaxTree attributes = CSharpSyntaxTree.ParseText(NativeAttributes, cancellationToken: token);
            using Stream metadata = typeof(SourceCompiler).Assembly.GetManifestResourceStream("ccsc.System.Runtime.dll")
                                    ?? throw new CompilationError("error CCSC0001: Missing embedded C# reference metadata.");
            CSharpCompilation compilation = CSharpCompilation.Create("ccsc_input", [ .. trees, attributes ],
                [ MetadataReference.CreateFromStream(metadata) ], new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true,
                    // Unsafe contexts downgrade ref-escape errors to CS9080–CS9097 warnings.
                    specificDiagnosticOptions: Enumerable.Range(9080, 18).ToDictionary(id => $"CS{id}", _ => ReportDiagnostic.Error)));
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
                    case FieldDeclarationSyntax field:
                        foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables) {
                            IFieldSymbol symbol = (IFieldSymbol) model.GetDeclaredSymbol(variable, token)!;
                            if (symbol.GetAttributes().Length != 0 || symbol.IsVolatile || symbol.IsConst || symbol.IsFixedSizeBuffer) {
                                throw CompilationError.At(variable, "Unsupported field modifiers or attributes.");
                            }
                            if (!symbol.IsStatic && IsObjectScalar(symbol.Type) && variable.Initializer == null) {
                                continue;
                            }
                            if (symbol.IsStatic && symbol.IsReadOnly && IsObject(symbol.Type) && variable.Initializer != null &&
                                model.GetOperation(variable.Initializer.Value, token) is IObjectCreationOperation { Constructor.IsImplicitlyDeclared: true, Arguments.Length: 0, Initializer: null } creation &&
                                SymbolEqualityComparer.Default.Equals(symbol.Type, creation.Type) &&
                                !((INamedTypeSymbol) symbol.Type).GetMembers().OfType<IFieldSymbol>().Any(f => !f.IsStatic && !f.IsReadOnly)) {
                                continue;
                            }
                            throw CompilationError.At(variable, "Expected a primitive instance field without an initializer or a static readonly reference to a fresh immutable object.");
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
        
        internal static bool IsObject(ITypeSymbol? type) {
            return type is INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: SpecialType.None, IsStatic: false, IsGenericType: false } named &&
                   named.DeclaringSyntaxReferences.Length != 0;
        }

        private static bool IsObjectScalar(ITypeSymbol type) {
            return type.SpecialType is SpecialType.System_Boolean or SpecialType.System_Char or SpecialType.System_Byte or SpecialType.System_SByte or
                SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32 or
                SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double;
        }

        private static SyntaxTree ParseUnsafe(string path, string text, CancellationToken token) {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(text, path: path, cancellationToken: token);
            CompilationUnitSyntax root = tree.GetCompilationUnitRoot(token);
            // A zero-width modifier establishes the Roslyn context without shifting source spans or trivia.
            IEnumerable<UsingDirectiveSyntax> aliases = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias != null && u.UnsafeKeyword.RawKind == 0);
            root = root.ReplaceNodes(aliases, (_, u) => u.WithUnsafeKeyword(SyntaxFactory.MissingToken(SyntaxKind.UnsafeKeyword)));
            IEnumerable<ClassDeclarationSyntax> classes = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Where(c => !c.Ancestors().OfType<ClassDeclarationSyntax>().Any() && !c.Modifiers.Any(SyntaxKind.UnsafeKeyword));
            return tree.WithRootAndOptions(root.ReplaceNodes(classes, (_, c) =>
                c.WithModifiers(c.Modifiers.Insert(0, SyntaxFactory.MissingToken(SyntaxKind.UnsafeKeyword)))), tree.Options);
        }
        
        private static SourceMethod BindMethod(MethodDeclarationSyntax method, SemanticModel model, CancellationToken token) {
            IMethodSymbol symbol = model.GetDeclaredSymbol(method, token)!;
            if (!symbol.IsStatic || symbol.IsGenericMethod || symbol.IsAsync || symbol.IsVararg
                || symbol.GetReturnTypeAttributes().Length != 0
                || method.Modifiers.Any(SyntaxKind.PartialKeyword)
                || method.ParameterList.Parameters.Any(p => p.AttributeLists.Count != 0 || p.Default != null ||
                                                            p.Modifiers.Any(m => m.Kind() is not (SyntaxKind.RefKeyword or SyntaxKind.InKeyword or
                                                                SyntaxKind.OutKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.ScopedKeyword)))) {
                throw CompilationError.At(method, "Expected a non-generic static method with supported value or reference parameters.");
            }
            string? nativeName = null;
            bool import = false;
            foreach (AttributeData attribute in symbol.GetAttributes()) {
                import = SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, model.Compilation.GetTypeByMetadataName("CCSC.NativeImportAttribute"));
                if (nativeName != null || !import && !SymbolEqualityComparer.Default.Equals(attribute.AttributeClass,
                    model.Compilation.GetTypeByMetadataName("CCSC.NativeExportAttribute"))) {
                    throw CompilationError.At(method, "Expected at most one native import or export attribute.");
                }
                if (attribute.ConstructorArguments is not [ { Value: string name } ] || name.Length == 0 ||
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
