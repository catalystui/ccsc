using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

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
                MethodEmitter emitter = new(ir.context, ir.Module, builder);
                foreach (SourceMethod method in methods) {
                    token.ThrowIfCancellationRequested();
                    emitter.Emit(method);
                }
                if (!ir.Module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error)) {
                    throw new CompilationError($"error CCSC2002: Invalid LLVM IR: {error}");
                }
                return ir;
            } catch {
                ir.Dispose();
                throw;
            }
        }
        
        public void Dispose() {
            Module.Dispose();
            context.Dispose();
        }
        
    }
    
}
