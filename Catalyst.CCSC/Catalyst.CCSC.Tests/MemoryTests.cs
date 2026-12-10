using System;
using System.IO;
using System.Threading.Tasks;

using LLVMSharp.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    [TestClass]
    public sealed class MemoryTests {
        
        public TestContext TestContext { get; set; } = null!;
        private DirectoryInfo output = null!;
        
        private string PathInOutput(string name) {
            return Path.Combine(output.FullName, name);
        }
        
        private static string ProgramFile(string name) {
            return Path.Combine(AppContext.BaseDirectory, "Programs", name);
        }
        
        [TestInitialize]
        public void Prepare() {
            output = Directory.CreateTempSubdirectory();
        }
        
        [TestCleanup]
        public void CleanUp() {
            output.Delete(true);
        }
        
        [TestMethod]
        public async Task NativePointersAndAliasing() {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "memory.obj" : "memory.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Memory.cs"), "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, """
                                      #include <stdint.h>
                                      #include <stdbool.h>
                                      extern int pick(int*);
                                      extern int* ref_cell(int*,int);
                                      extern int memory(int*);
                                      extern int64_t dist(int**,uint32_t);
                                      extern int ptr_size(void);
                                      extern int stack(int);
                                      extern int arguments(int);
                                      extern int64_t reference_modes(void);
                                      extern bool pointer_bits(void*);
                                      int* native_alias(int* x,const int* y,int* z) { *z=*y; *x+=*y; return x; }
                                      int main(void) {
                                          int p[4]={0}; int* pp[4]={p};
                                          if (pick(p)!=15 || ref_cell(p,1)!=p+1) return 1;
                                          if (memory(p)!=95 || p[0]!=22 || p[1]!=30 || p[2]!=22) return 2;
                                          if (dist(pp,2)!=-2 || ptr_size()!=sizeof(void*)+5) return 3;
                                          if (stack(3)!=30 || arguments(3)!=18) return 4;
                                          if (!pointer_bits(p) || !pointer_bits(0)) return 5;
                                          if (reference_modes()!=39) return 6;
                                          return 0;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task HelloWorldLinksWithoutACaller() {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "hello.obj" : "hello.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("HelloWorld.cs"), "-o", obj ]));
            Assert.AreEqual("Hello, world!" + Environment.NewLine,
                await NativeCaller.LinkAndRun(output.FullName, null, obj, TestContext.CancellationToken));
        }
        
        [TestMethod]
        public async Task MemoryIrIsIndependentlyConsumable() {
            string ir = PathInOutput("memory.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Memory.cs"), "--ir-only", "-o", ir ]));
            string text = File.ReadAllText(ir);
            Assert.DoesNotContain("target datalayout", text);
            Assert.DoesNotContain("getelementptr inbounds", text);
            Assert.DoesNotContain("noalias", text);
            Assert.Contains("getelementptr (ptr, ptr null", text);
            Assert.Contains("load i32, ptr", text);
            Assert.Contains("align 1", text);
            foreach (int bits in new[] {
                32, 64
            }) {
                using LLVMContextRef context = LLVMContextRef.Create();
                using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
                module.DataLayout = $"e-p:{bits}:{bits}";
                using LLVMPassBuilderOptionsRef options = LLVMPassBuilderOptionsRef.Create();
                LLVMValueRef size = module.GetNamedFunction("ptr_size");
                size.RunPassesOnFunction("instcombine<no-verify-fixpoint>", default, options);
                LLVMValueRef ret = size.EntryBasicBlock.Terminator;
                Assert.AreEqual("i32 " + (bits / 8 + 5), ret.GetOperand(0).PrintToString());
            }
        }
        
        [TestMethod]
        [DoNotParallelize]
        public async Task ImplicitUnsafePreservesMappedLineAndColumn() {
            string source = PathInOutput("Mapped.cs");
            File.WriteAllText(source, "using P = int*;\n#line 42 \"example.cs\"\npartial class C { static int F(P p) => Missing; }");
            using StringWriter errors = new();
            TextWriter previous = Console.Error;
            try {
                Console.SetError(errors);
                Assert.AreNotEqual(0, await Program.Main([ source, "--ir-only" ]));
            } finally {
                Console.SetError(previous);
            }
            Assert.Contains("example.cs(42,40): error CS0103", errors.ToString());
        }
        
        [TestMethod]
        [DataRow("void F(in int x) { x++; }", "CS8331")]
        [DataRow("void F(out int x) {}", "CS0177")]
        [DataRow("ref int F() { int x = 1; return ref x; }", "CS9091")]
        [DataRow("int F(void* x) => *x;", "CS0242")]
        [DataRow("int* F(byte* p) => p;", "CS0266")]
        [DataRow("int F() { int* p = stackalloc int[-1]; return 1; }", "CS0247")]
        [DataRow("nint F(int* p) => (nint)p;", "CCSC1001")]
        [DoNotParallelize]
        public async Task RejectsInvalidMemoryOperations(string method, string expected) {
            string source = PathInOutput("Bad.cs"), ir = PathInOutput("Bad.ll");
            File.WriteAllText(source, "class Bad {\n    static " + method + "\n}");
            using StringWriter errors = new();
            TextWriter previous = Console.Error;
            try {
                Console.SetError(errors);
                Assert.AreNotEqual(0, await Program.Main([ source, "--ir-only" ]));
            } finally {
                Console.SetError(previous);
            }
            Assert.Contains(expected, errors.ToString());
            Assert.Contains("Bad.cs(2,", errors.ToString());
            Assert.IsFalse(File.Exists(ir));
        }
        
    }
    
}
