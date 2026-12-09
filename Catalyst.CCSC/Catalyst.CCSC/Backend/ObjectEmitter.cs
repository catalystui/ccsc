using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

namespace Catalyst.CCSC.Backend {

    internal static class ObjectEmitter {

        static ObjectEmitter() {
            if (!OperatingSystem.IsMacOS()) {
                return;
            }
            Lazy<IntPtr> library = new(() => {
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
            });
            LLVM.ResolveLibrary += (name, _, _) => name == "libLLVM" ? library.Value : IntPtr.Zero;
        }

        internal static unsafe void Emit(List<SourceMethod> methods, string source, string output, string? ir, CancellationToken token) {
            if (LLVM.InitializeNativeTarget() != 0 || LLVM.InitializeNativeAsmPrinter() != 0) {
                throw new CompilationError("error CCSC2001: LLVM does not support the host target.");
            }
            string triple = LLVMTargetRef.DefaultTriple;
            LLVMTargetRef target = LLVMTargetRef.GetTargetFromTriple(triple);
            LLVMTargetMachineRef machine = target.CreateTargetMachine(triple, "generic", "",
                LLVMCodeGenOptLevel.LLVMCodeGenLevelDefault, LLVMRelocMode.LLVMRelocPIC, LLVMCodeModel.LLVMCodeModelDefault);
            if (machine.Handle == 0) {
                throw new CompilationError($"error CCSC2001: Cannot create target machine for {triple}.");
            }
            try {
                using LLVMContextRef context = LLVMContextRef.Create();
                using LLVMModuleRef module = context.CreateModuleWithName(Path.GetFileName(source));
                module.Target = triple;
                LLVMTargetDataRef layout = machine.CreateTargetDataLayout();
                try {
                    module.DataLayout = layout.StringRepresentation;
                } finally {
                    LLVM.DisposeTargetData(layout);
                }
                using LLVMBuilderRef builder = context.CreateBuilder();
                MethodEmitter emitter = new(context, module, builder);
                foreach (SourceMethod method in methods) {
                    token.ThrowIfCancellationRequested();
                    emitter.Emit(method);
                }
                if (!module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error)) {
                    throw new CompilationError($"error CCSC2002: Invalid LLVM IR: {error}");
                }
                // Emit beside the destination and replace it only after successful code generation.
                string? irText = ir != null ? module.PrintToString() : null;
                string temp = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try {
                    if (!machine.TryEmitToFile(module, temp, LLVMCodeGenFileType.LLVMObjectFile, out error)) {
                        throw new CompilationError($"error CCSC2003: Cannot emit '{output}': {error}");
                    }
                    if (ir != null) {
                        string irTemp = ir + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try {
                            File.WriteAllText(irTemp, irText);
                            File.Move(irTemp, ir, true);
                        } finally {
                            File.Delete(irTemp);
                        }
                    }
                    File.Move(temp, output, true);
                } finally {
                    File.Delete(temp);
                }
            } finally {
                LLVM.DisposeTargetMachine(machine);
            }
        }

    }

}
