using System;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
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
        [DataRow("-O0")]
        [DataRow("-O2")]
        [DataRow("-Oz")]
        public async Task ObjectLifetimesAndIdentityExecute(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "objects.obj" : "objects.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Objects.cs"), optimization, "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, """
                                      #include <stdint.h>
                                      #include <stdbool.h>
                                      extern int eliminate(void), effects(void), frame(int), region(int), repeat(int), reset(int), nested(void);
                                      extern int64_t scalars(int), ordered(void);
                                      extern bool singletons(void);
                                      int main(void) {
                                          if (eliminate()!=23 || effects()!=3 || scalars(-7)!=-14) return 1;
                                          if (frame(40)!=41 || region(10)!=11 || region(-2)!=0) return 2;
                                          if (!singletons() || repeat(8)!=8 || nested()!=9) return 3;
                                          if (reset(100000)!=100000 || ordered()!=23) return 4;
                                          return 0;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }

        [TestMethod]
        public async Task ObjectPlacementIsVisibleInPortableIr() {
            string ir = PathInOutput("objects.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Objects.cs"), "--ir-only", "-o", ir ]));
            foreach (int bits in new[] { 32, 64 }) {
                using LLVMContextRef context = LLVMContextRef.Create();
                using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
                Assert.IsTrue(string.IsNullOrEmpty(module.DataLayout));
                module.DataLayout = $"e-p:{bits}:{bits}-i64:{bits}";
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
                int defined = 0;
                for (LLVMValueRef f = module.FirstFunction; f.Handle != 0; f = f.NextFunction) {
                    Assert.IsFalse(f.IsDeclaration, f.Name);
                    defined++;
                }
                // Each of the source methods has one definition. No support routines are linked or declared.
                Assert.AreEqual(19, defined);
                string text = module.PrintToString();
                Assert.DoesNotContain("atomic", text);
                Assert.DoesNotContain("cmpxchg", text);
                LLVMValueRef eliminated = module.GetNamedFunction("eliminate");
                Assert.AreEqual(eliminated.EntryBasicBlock.Terminator, eliminated.EntryBasicBlock.FirstInstruction);
                string scalar = module.GetNamedFunction("scalars").PrintToString();
                Assert.Contains("alloca i32", scalar);
                Assert.Contains("alloca i64", scalar);
                Assert.DoesNotContain("ptr %cell,", scalar);
                Assert.DoesNotContain("getelementptr", scalar);
                Assert.Contains("object.frame = alloca", module.GetNamedFunction("frame").PrintToString());
                Assert.Contains("object.region = alloca", module.GetNamedFunction("region").PrintToString());
                LLVMTypeRef cell = module.GetNamedFunction("frame").EntryBasicBlock.FirstInstruction.AllocatedType;
                LLVMTypeRef region = module.GetNamedFunction("region").EntryBasicBlock.FirstInstruction.AllocatedType;
                Assert.AreEqual((ulong) (bits / 8), module.DataLayoutObject.OffsetOfElement(cell, 1));
                Assert.AreEqual((ulong) (bits / 8 + 8), module.DataLayoutObject.OffsetOfElement(region, 1));
                LLVMValueRef make = module.GetNamedFunction("ccsc.Objects.Make$System_Int32");
                Assert.AreEqual(context.VoidType, make.ReturnType);
                Assert.AreEqual(2u, make.ParamsCount);
                Assert.DoesNotContain("alloca {", make.PrintToString());
                LLVMValueRef choose = module.GetNamedFunction("ccsc.Objects.Choose$System_Boolean$Class_4_Cell$Class_4_Cell");
                Assert.AreEqual(context.CreatePointerType(0), choose.ReturnType);
                Assert.AreEqual(3u, choose.ParamsCount);
                string reset = module.GetNamedFunction("reset").PrintToString();
                Assert.Contains("object.frame = alloca", reset);
                Assert.IsTrue(reset.IndexOf("object.frame = alloca", StringComparison.Ordinal) < reset.IndexOf("loop.test:", StringComparison.Ordinal));
                Assert.IsTrue(module.GetNamedGlobal("ccsc.static.First").IsGlobalConstant);
                Assert.IsTrue(module.GetNamedGlobal("ccsc.static.Second").IsGlobalConstant);
                using LLVMPassBuilderOptionsRef options = LLVMPassBuilderOptionsRef.Create();
                LLVMValueRef function = module.GetNamedFunction("scalars");
                function.RunPassesOnFunction("sroa,mem2reg", default, options);
                Assert.DoesNotContain("alloca", function.PrintToString());
                Assert.DoesNotContain("load ", function.PrintToString());
            }
        }

        [TestMethod]
        public async Task FreestandingObjectExecutableHasNoImports() {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) {
                Assert.Inconclusive("Direct executable generation requires Windows x64.");
            }
            string entry = PathInOutput("Entry.cs"), exe = PathInOutput("objects.exe");
            File.WriteAllText(entry, "class Entry { [CCSC.NativeExport(\"start\")] static void Start() { Objects.Region(3); Objects.Reentrant(); } }");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Objects.cs"), entry, "--exe", "--entry", "start", "-O0", "-o", exe ]));
            using FileStream stream = File.OpenRead(exe);
            using PEReader reader = new(stream);
            PEHeader header = reader.PEHeaders.PEHeader!;
            Assert.AreEqual(0, header.ImportTableDirectory.Size);
            Assert.AreEqual(0, header.CorHeaderTableDirectory.Size);
            Assert.AreNotEqual(0, header.ExceptionTableDirectory.Size);
        }

        [TestMethod]
        [DataRow("class C { public C Next; }", "primitive instance field")]
        [DataRow("class C { System.WeakReference<C> weak; }", "primitive instance field")]
        [DataRow("class C { static void F(C c) { lock (c) {} } }", "Unsupported statement")]
        [DataRow("class C { static void F() { try { new C(); } finally {} } }", "Unsupported statement")]
        [DataRow("class C { ~C() {} }", "Unsupported declaration")]
        [DataRow("class C { public int N = 4; }", "primitive instance field")]
        [DataRow("class C { static C saved; }", "static readonly")]
        [DataRow("class C { int n; static readonly C shared = new C(); }", "immutable object")]
        [DataRow("class C { static C Escape(C arg, bool b) { if (b) return arg; return new C(); } }", "proven fresh origin")]
        [DataRow("class C { static C Pick(C x) => x; static C Escape() => Pick(new C()); }", "proven fresh origin")]
        [DataRow("class C { static C Escape(C x) { x = new C(); return x; } }", "proven fresh origin")]
        [DataRow("class C { static C Escape(bool b) { var a = new C(); if (b) return a; return new C(); } }", "potentially live")]
        [DataRow("class C { [CCSC.NativeImport(\"keep\")] static extern void Keep(C c); }", "internal by-value")]
        [DataRow("public class C { public static C Leak() => new C(); }", "internal by-value")]
        [DataRow("class C { static void F(ref C c) { } }", "internal by-value")]
        [DataRow("class C { int x; static ref int Bad() { var c = new C(); return ref c.x; } }", "addressable")]
        [DataRow("class C { static void F() { C c = default; } }", "Unsupported object reference")]
        [DataRow("class C { static bool F(int n) { var prior = new C(); while (n-- > 0) { var next = new C(); if (prior == next) return true; prior = next; } return false; } }", "loop-carried")]
        [DataRow("class C { static void F() { var c = new C(); C* p = &c; } }", "Raw pointers")]
        [DoNotParallelize]
        public async Task RejectsUnprovenObjectLifetimes(string declaration, string expected) {
            string input = PathInOutput("Rejected.cs"), ir = PathInOutput("rejected.ll");
            File.WriteAllText(input, declaration + " class Anchor { static void Run() {} }");
            using StringWriter errors = new();
            TextWriter previous = Console.Error;
            try {
                Console.SetError(errors);
                Assert.AreNotEqual(0, await Program.Main([ input, "--ir-only", "-o", ir ]));
            } finally {
                Console.SetError(previous);
            }
            Assert.Contains("error CCSC1001", errors.ToString());
            Assert.Contains(expected, errors.ToString());
            Assert.IsFalse(File.Exists(ir));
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
