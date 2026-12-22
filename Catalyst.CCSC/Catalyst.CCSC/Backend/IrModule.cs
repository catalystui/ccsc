using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;

namespace Catalyst.CCSC.Backend {
    
    internal sealed class IrModule : IDisposable {
        
        private readonly LLVMContextRef context;
        internal LLVMModuleRef Module { get; }
        
        static IrModule() {
            Lazy<IntPtr> library = new(() => {
                if (OperatingSystem.IsMacOS()) {
                    string bundled = Path.Combine(AppContext.BaseDirectory, "libLLVM.dylib");
                    if (NativeLibrary.TryLoad(bundled, out IntPtr handle)) {
                        return handle;
                    }
                    // The bundled dylib can depend on an older Homebrew Z3. Prefer an installed
                    // LLVM of the same ABI version when those dependencies are unavailable.
                    string prefix = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "/opt/homebrew" : "/usr/local";
                    string version = $"{LLVM.MajorVersion}.{LLVM.MinorVersion}";
                    string installed = Path.Combine(prefix, "opt", $"llvm@{LLVM.MajorVersion}", "lib", $"libLLVM.{version}.dylib");
                    return NativeLibrary.TryLoad(installed, out handle) ? handle : IntPtr.Zero;
                } else if (OperatingSystem.IsWindows()) {
                    string bundled = Path.Combine(AppContext.BaseDirectory, "libLLVM.dll");
                    if (NativeLibrary.TryLoad(bundled, out IntPtr handle)) {
                        return handle;
                    }
                }
                return IntPtr.Zero;
            });
            LLVM.ResolveLibrary += (name, _, _) => name == "libLLVM" ? library.Value : IntPtr.Zero;
        }
        
        private IrModule(string source) {
            context = LLVMContextRef.Create();
            Module = context.CreateModuleWithName(Path.GetFileName(source));
        }
        
        internal static IrModule Generate(string source, List<SourceMethod> methods, CancellationToken token) {
            IrModule ir = new(source);
            try {
                using LLVMBuilderRef builder = ir.context.CreateBuilder();
                DispatchPlan dispatch = new(methods);
                Dictionary<IMethodSymbol, ObjectPlan> plans = ObjectPlan.Analyze(methods, dispatch);
                MethodEmitter emitter = new(ir.context, ir.Module, builder, plans, dispatch);
                ILookup<string, SourceMethod> byName = methods.Where(m => m.Symbol.IsStatic && m.Symbol.MethodKind == MethodKind.Ordinary).ToLookup(m => m.Symbol.Name, StringComparer.Ordinal);
                HashSet<string> names = new(StringComparer.Ordinal);
                foreach (SourceMethod method in methods) {
                    token.ThrowIfCancellationRequested();
                    IMethodSymbol symbol = method.Symbol;
                    if (plans[symbol].JoinForwarder) {
                        continue;
                    }
                    // Keep the original C ABI for unique public entry points in global public classes.
                    bool legacy = !method.Specialized && symbol.MethodKind == MethodKind.Ordinary && symbol.IsStatic && symbol.DeclaredAccessibility == Accessibility.Public &&
                                  symbol.ContainingType.DeclaredAccessibility == Accessibility.Public &&
                                  symbol.ContainingType.ContainingType == null && symbol.ContainingNamespace.IsGlobalNamespace &&
                                  byName[symbol.Name].Count() == 1;
                    string name = method.NativeName ?? (legacy ? symbol.Name : Mangle(symbol));
                    if (!names.Add(name)) {
                        throw CompilationError.At(symbol.DeclaringSyntaxReferences[0].GetSyntax(token), $"Duplicate native symbol '{name}'.");
                    }
                    emitter.Declare(symbol, name, legacy || method.NativeName != null);
                }
                for (int i = 0; i < methods.Count; i++) {
                    SourceMethod method = methods[i];
                    token.ThrowIfCancellationRequested();
                    if (method.Defined && !plans[method.Symbol].JoinForwarder) {
                        emitter.EmitBody(method, plans[method.Symbol]);
                    }
                }
                Verify();
                // An unreachable internal method must not pull a provider
                // into a primitive-only module, including at O0.
                if (methods.Any(m => m.Specialized || SourceCompiler.IsSlot(m.Symbol) || m.Symbol.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.UserDefinedOperator or MethodKind.Conversion) || plans.Values.Any(plan => plan.Monitors.Count != 0) || emitter.UsesAtomics || ir.Module.GetNamedFunction("ccsc.heap.acquire").Handle != 0 || ir.Module.GetNamedFunction("ccsc.thread.start").Handle != 0) {
                    using LLVMPassBuilderOptionsRef options = LLVMPassBuilderOptionsRef.Create();
                    if (!ir.Module.TryRunPasses("globaldce,strip-dead-prototypes", default, options, out string passError)) {
                        throw new CompilationError($"error CCSC2004: Cannot determine reachable compiler support: {passError}");
                    }
                    Verify();
                    // Abstract prototypes can be referenced by unreachable
                    // helpers. Never expose one as a native dependency.
                    foreach (SourceMethod method in methods) {
                        if (method.Symbol.IsAbstract && ir.Module.GetNamedFunction(Mangle(method.Symbol)).Handle != 0) {
                            throw CompilationError.At(SourceCompiler.Declaration(method.Symbol), "Cannot resolve a reachable abstract call to a concrete implementation.");
                        }
                    }
                }
                return ir;
                
                void Verify() {
                    if (!ir.Module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error)) {
                        throw new CompilationError($"error CCSC2002: Invalid LLVM IR: {error}");
                    }
                }
            } catch {
                ir.Dispose();
                throw;
            }
        }
        
        private static string Mangle(IMethodSymbol method) {
            // C# identifiers cannot contain dots or dollar signs. MetadataName also distinguishes file-local types.
            Stack<string> path = new();
            for (ISymbol? scope = method; scope is IMethodSymbol or INamedTypeSymbol or INamespaceSymbol { IsGlobalNamespace: false }; scope = scope.ContainingSymbol) {
                path.Push(scope.MetadataName);
            }
            string result = method.MethodKind == MethodKind.Conversion ? "$to_" + TypeName(method.ReturnType) : "";
            return "ccsc." + string.Join(".", path) + result + "$" + string.Join("$", method.Parameters.Select(p => (p.RefKind == RefKind.None ? "" : p.RefKind + "_") + TypeName(p.Type)));
        }
        
        private static string TypeName(ITypeSymbol type) {
            if (SourceCompiler.IsObject(type) || SourceCompiler.IsStruct(type)) {
                Stack<string> parts = new();
                for (ISymbol? scope = type; scope is INamedTypeSymbol or INamespaceSymbol { IsGlobalNamespace: false }; scope = scope.ContainingSymbol) {
                    parts.Push(scope.MetadataName.Length + "_" + scope.MetadataName);
                }
                return (SourceCompiler.IsStruct(type) ? "Struct_" : "Class_") + string.Concat(parts);
            }
            return type is IPointerTypeSymbol pointer ? "Ptr_" + TypeName(pointer.PointedAtType) : type.SpecialType.ToString();
        }
        
        public void Dispose() {
            Module.Dispose();
            context.Dispose();
        }
        
    }
    
}
