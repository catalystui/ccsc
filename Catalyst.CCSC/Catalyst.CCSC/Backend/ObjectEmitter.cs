using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

namespace Catalyst.CCSC.Backend {
    
    internal static class ObjectEmitter {
        
        internal static unsafe void Emit(LLVMModuleRef module, string output, bool x64) {
            string triple = LLVMTargetRef.DefaultTriple;
            if (x64) {
                LLVM.InitializeX86TargetInfo();
                LLVM.InitializeX86Target();
                LLVM.InitializeX86TargetMC();
                LLVM.InitializeX86AsmPrinter();
                triple = "x86_64" + triple[triple.IndexOf('-')..];
            } else if (LLVM.InitializeNativeTarget() != 0 || LLVM.InitializeNativeAsmPrinter() != 0) {
                throw new CompilationError("error CCSC2001: LLVM does not support the host target.");
            }
            LLVMTargetRef target = LLVMTargetRef.GetTargetFromTriple(triple);
            LLVMTargetMachineRef machine = target.CreateTargetMachine(triple, "generic", "",
                LLVMCodeGenOptLevel.LLVMCodeGenLevelDefault, LLVMRelocMode.LLVMRelocPIC, LLVMCodeModel.LLVMCodeModelDefault);
            if (machine.Handle == 0) {
                throw new CompilationError($"error CCSC2001: Cannot create target machine for {triple}.");
            }
            try {
                module.Target = triple;
                LLVMTargetDataRef layout = machine.CreateTargetDataLayout();
                try {
                    module.DataLayout = layout.StringRepresentation;
                } finally {
                    LLVM.DisposeTargetData(layout);
                }
                if (!machine.TryEmitToFile(module, output, LLVMCodeGenFileType.LLVMObjectFile, out string error)) {
                    throw new CompilationError($"error CCSC2003: Cannot emit native object: {error}");
                }
            } finally {
                LLVM.DisposeTargetMachine(machine);
            }
        }
        
    }
    
}
