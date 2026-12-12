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
        [DataRow("Objects.cs", "Objects.Region(3); Objects.Reentrant();")]
        [DataRow("Lifetimes.cs", "Lifetimes.Shared(1200); Lifetimes.Cycles(50);")]
        public async Task FreestandingObjectExecutableHasNoImports(string program, string body) {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) {
                Assert.Inconclusive("Direct executable generation requires Windows x64.");
            }
            string entry = PathInOutput("Entry.cs"), exe = PathInOutput("objects.exe");
            File.WriteAllText(entry, "class Entry { [CCSC.NativeExport(\"start\")] static void Start() { " + body + " } }");
            Assert.AreEqual(0, await Program.Main([ ProgramFile(program), entry, "--exe", "--entry", "start", "-O0", "-o", exe ]));
            using FileStream stream = File.OpenRead(exe);
            using PEReader reader = new(stream);
            PEHeader header = reader.PEHeaders.PEHeader!;
            Assert.AreEqual(0, header.ImportTableDirectory.Size);
            Assert.AreEqual(0, header.CorHeaderTableDirectory.Size);
            Assert.AreNotEqual(0, header.ExceptionTableDirectory.Size);
        }

        [TestMethod]
        [DataRow("class C { static C F() { C Inner(C p) => p; return new C(); } static C G() => F(); }", "closure capture", "CCSC1001")]
        [DataRow("class C { int value; static int Bad() { C a = null; return a!.value; } }", "non-null", "CCSC1002")]
        [DataRow("class C { C next; static void Bad(int n) { C a = null; for (int i=0;i<4;i++) { i=n; a=new C {next=a}; } } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { int x; static int Read() { C a = null; return a.x; } }", "non-null", "CCSC1002")]
        [DataRow("class C { int x; static int Read(C? a) { if (a != null) { a = null; return a.x; } return 0; } }", "non-null", "CCSC1002")]
        [DataRow("class C { int x; static int Read(C a) => a.x; static int Bad() => Read(null); }", "non-null", "CCSC1002")]
        [DataRow("class C { C next; static void Set(C external) { external.next = new C(); } }", "borrowed or caller-owned", "CCSC1002")]
        [DataRow("class C { C next; static void Grow(int n) { C head = null; while (n-- > 0) head = new C { next = head }; } }", "finite capacity", "CCSC1003")]
        [DataRow("class C { C next; static C Deep(int n) => new C { next = n > 0 ? Deep(n-1) : null }; }", "recursive caller-owned", "CCSC1002")]
        [DataRow("class C { C next; static C Bad(int n) { C x = null; while (n-- > 0) { C y = new C {next=x}; x=y; if (n>0) continue; y.next=null; } return x; } }", "caller destination", "CCSC1002")]
        [DataRow("class C { C next; static void Bad(int n) { C x = null; while (n-- > 0) { C y = new C {next=x}; x=y; if (n>0) continue; y.next=null; } } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static void Bad() { C x=null; for(int i=0;i<=2147483647;i++) x=new C {next=x}; } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static void Bad() { C x=null; for(int i=0;i<2147483647;i+=2) x=new C {next=x}; } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static void Bad() { C x=null; for(int i=0;i<50000;i++) for(int j=0;j<50000;j++) x=new C {next=x}; } }", "portable index", "CCSC1002")]
        [DataRow("class C { C next; static void Bad() { C x=null; for(int i=0;i<400000000;i++) x=new C {next=x}; } }", "32-bit object size", "CCSC1002")]
        [DataRow("class A { public int x; } class C { readonly A child; C(A a) { child=a; } static readonly C root=new C(new A()); }", "immutable object", "CCSC1001")]
        [DataRow("class C { System.WeakReference<C> weak; }", "primitive instance field", "CCSC1001")]
        [DataRow("class C { static void F(C c) { lock (c) {} } }", "Unsupported statement", "CCSC1001")]
        [DataRow("class C { static void F() { try { new C(); } finally {} } }", "Unsupported statement", "CCSC1001")]
        [DataRow("class C { ~C() {} }", "Unsupported declaration", "CCSC1001")]
        [DataRow("class C { public int N = 4; }", "primitive instance field", "CCSC1001")]
        [DataRow("class C { static C saved; }", "static readonly", "CCSC1001")]
        [DataRow("class C { int n; static readonly C shared = new C(); }", "immutable object", "CCSC1001")]
        [DataRow("class C { [CCSC.NativeImport(\"keep\")] static extern void Keep(C c); }", "internal by-value", "CCSC1001")]
        [DataRow("public class C { public static C Leak() => new C(); }", "internal by-value", "CCSC1001")]
        [DataRow("class C { static void F(ref C c) { } }", "internal by-value", "CCSC1001")]
        [DataRow("class C { int x; static ref int Bad() { var c = new C(); return ref c.x; } }", "addressable", "CCSC1001")]
        [DataRow("class C { static void F() { var c = new C(); C* p = &c; } }", "Raw pointers", "CCSC1001")]
        [DoNotParallelize]
        public async Task RejectsUnprovenObjectLifetimes(string declaration, string expected, string code) {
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
            Assert.Contains("error " + code, errors.ToString());
            Assert.Contains(expected, errors.ToString());
            Assert.IsFalse(File.Exists(ir));
        }

        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task CallerGraphsExecute(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "graphs.obj" : "graphs.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Graphs.cs"), optimization, "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, """
                                      extern int churn(int, unsigned), nested_graphs(int), frozen(void), graphs(int), graph_loop(int), snapshots(int), wrapped(int), recursive_graph(int), overwrite(int), branches(int), sliding_cycle(int), separate_groups(int), bounded(int), field_owner(int), loop_scope(int);
                                      int main(void) {
                                          for (int i = -100; i <= 100; ++i) {
                                              int x = 0, y = 0, sum = 0;
                                              for (int j = 0; j < i; j++) {
                                                  if (j % 2 == 0) x = j + 1;
                                                  if (j % 3 == 0) y = j + 1;
                                                  if (j % 5 == 0) x = 0;
                                                  if (j % 3 != 0) sum += j;
                                              }
                                              if (overwrite(i) != sum) return 7;
                                              if (branches(i) != (i < 0 ? -i : i) + 5) return 8;
                                              if (separate_groups(i) != i + 66) return 9;
                                              int total = 0;
                                              for (int k = 10; k >= 0 && k > i; k -= 2) total += k;
                                              if (bounded(i) != total) return 11;
                                              if (field_owner(i) != (i > 0 ? (i-1)/2*2 : 0)) return 15;
                                              if (snapshots(i) != (i > 0 ? i : 0) + x + y) return 4;
                                              if (graphs(i) != 54) return 1;
                                              if (wrapped(i) != i + 1) return 5;
                                              if (i >= 0 && recursive_graph(i) != (i % 2 ? 3742 : 4237)) return 6;
                                              int k = i - 1;
                                              if (graph_loop(i) != (i <= 0 ? 0 : k + k/2*2 + k/3*3)) return 2;
                                          }
                                          for (unsigned k = 0; k < 1024; k++) {
                                              unsigned seed = k * 113u;
                                              int a = 0, b = 0, c = 0;
                                              for (int i = 1; i <= (int)k; i++) {
                                                  seed = seed * 1664525u + 1013904223u;
                                                  if (seed & 128) a = i;
                                                  if (seed & 256) { c = b; b = i; }
                                                  if (seed & 512) b = a;
                                                  if (seed & 1024) a = 0;
                                                  if (!(seed & 2048) && (seed & 4096)) c = a;
                                              }
                                              if (churn((int)k, k * 113u) != (a == b) + 2*(b == c) + 3*a + 5*b + 7*c) return 13;
                                          }
                                          if (nested_graphs(70000) != 560000) return 14;
                                          if (loop_scope(10000) != 90000) return 16;
                                          if (frozen() != 13) return 12;
                                          if (sliding_cycle(1000000) != 999999) return 10;
                                          return graph_loop(1000000) == 2999996 ? 0 : 3;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }

        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task SharedOwnersAndCyclesExecute(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "lifetime.obj" : "lifetime.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Lifetimes.cs"), optimization, "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, """
                                      extern int shared(int), mixed(int), cycles(int), chain(int), unique(int), aliases(int), markers(void), boxed(int), transfer(int), recur(int), temporary(int);
                                      static int expected(int n) {
                                          int first=0, second=0, member=0, count=0;
                                          for(int i=0;i<n;i++) {
                                              count++;
                                              if(i%2==0) first=i;
                                              if(i%3==0) second=i;
                                              if(i%5==0) member=i;
                                              if(i%7==0) first=second;
                                              if(i%11==0) second=0;
                                              if(i%13==0) continue;
                                              if(i==1100) break;
                                          }
                                          return first+second+member+count;
                                      }
                                      int main(void) {
                                          for(int i=0;i<1200;i+=7) {
                                              if(shared(i)!=expected(i)) return 1;
                                              if(mixed(i)!=10 || aliases(i)!=i+1 || boxed(i)!=i+3) return 2;
                                              int last=i-1;
                                              if(cycles(i)!=(i ? last/2*2 + last/3*3 + 4 : 0)) return 3;
                                              if(unique(i)!=i || recur(i%30)!=((i%2)?23:19)) return 4;
                                              int saved=-1;
                                              for(int j=0;j<i;j++) {
                                                  int current=j;
                                                  if(j%2==0) { saved=current; current=-1; }
                                                  if(j%5==0) current=saved;
                                                  if(j%11==0) saved=current;
                                              }
                                              if(transfer(i)!=saved || temporary(i)!=i*(i+1)/2) return 7;
                                          }
                                          for(int i=0;i<7;i++) if(chain(i)!=i*(i+1)/2) return 5;
                                          if(chain(-1)!=21 || cycles(100000)!=200001 || markers()!=37) return 6;
                                          return 0;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }

        [TestMethod]
        public async Task GraphStorageLiveness() {
            string ir = PathInOutput("graphs.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Graphs.cs"), "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            Assert.Contains("object.frame = alloca", module.GetNamedFunction("branches").PrintToString());
            Assert.Contains("region.objects = alloca [6 x", module.GetNamedFunction("bounded").PrintToString());
            Assert.Contains("region.objects = alloca [7 x", module.GetNamedFunction("nested_graphs").PrintToString());
            string churn = module.GetNamedFunction("churn").PrintToString();
            Assert.Contains("region.counts = alloca [4 x i8]", churn);
            Assert.Contains("owners.release", churn);
            string field = module.GetNamedFunction("field_owner").PrintToString();
            Assert.Contains("region.objects = alloca [2 x", field);
            Assert.DoesNotContain("region.counts", field);
            string sliding = module.GetNamedFunction("sliding_cycle").PrintToString();
            Assert.Contains("region.objects = alloca [2 x", sliding);
            Assert.DoesNotContain("region.counts", sliding);
            Assert.DoesNotContain("region.cursor", sliding);
            string separate = module.GetNamedFunction("separate_groups").PrintToString();
            Assert.Contains("alloca [12 x", separate);
            Assert.Contains("alloca [2 x", separate);
            string overwrite = module.GetNamedFunction("overwrite").PrintToString();
            Assert.Contains("object.frame = alloca", overwrite);
            Assert.DoesNotContain("region.objects", overwrite);
            Assert.Contains("region.counts = alloca [4 x i8]", module.GetNamedFunction("graph_loop").PrintToString());
            Assert.DoesNotContain("region.objects", module.GetNamedFunction("snapshots").PrintToString());
        }

        [TestMethod]
        public async Task ReadOnlyLoopOwnersPromoteToValues() {
            string ir = PathInOutput("bench.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("OwnershipBench.cs"), "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            LLVMValueRef shared = module.GetNamedFunction("bench_shared");
            Assert.DoesNotContain("region.", shared.PrintToString());
            Assert.DoesNotContain("alloca ptr", shared.PrintToString());
            Assert.Contains("region.counts", module.GetNamedFunction("bench_cycle").PrintToString());
            using LLVMPassBuilderOptionsRef options = LLVMPassBuilderOptionsRef.Create();
            Assert.IsTrue(module.TryRunPasses("default<O2>", default, options, out string error), error);
            Assert.DoesNotContain("alloca", shared.PrintToString());
        }

        [TestMethod]
        [DataRow(255, 8)]
        [DataRow(256, 16)]
        public async Task OwnerCountBoundaries(int owners, int bits) {
            string input = PathInOutput("Boundary.cs");
            string ir = PathInOutput("boundary.ll");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "boundary.obj" : "boundary.o");
            System.Text.StringBuilder source = new("class Item { public int Value; } public class Owners { [CCSC.NativeExport(\"boundary\")] public static int Run(int n) {");
            for (int i = 0; i < owners; i++) {
                source.Append($"Item x{i} = null;");
            }
            source.Append("for (int j = 0; j < n; j++) { Item current = new Item { Value = j };");
            for (int i = 0; i < owners; i++) {
                source.Append($"x{i} = current;");
            }
            source.Append("}");
            for (int i = 1; i < owners; i++) {
                source.Append($"if (x0 != x{i}) return -2;");
            }
            source.Append("return x0 == null ? -1 : x0.Value; } }");
            File.WriteAllText(input, source.ToString());
            Assert.AreEqual(0, await Program.Main([ input, "--emit-ir", ir, "-o", obj ]));
            Assert.Contains($"region.counts = alloca [{owners + 1} x i{bits}]", File.ReadAllText(ir));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, "extern int boundary(int); int main(void) { return boundary(0) != -1 || boundary(1000) != 999; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }

        [TestMethod]
        public async Task BoundedOwnershipIrAndLayout() {
            string ir = PathInOutput("lifetimes.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Lifetimes.cs"), "--ir-only", "-o", ir ]));
            foreach (int bits in new[] { 32, 64 }) {
                using LLVMContextRef context = LLVMContextRef.Create();
                using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
                string text = module.PrintToString();
                foreach (string line in text.Split('\n')) {
                    if (line.StartsWith("declare ", StringComparison.Ordinal)) {
                        Assert.Contains("@llvm.trap()", line);
                    }
                }
                Assert.DoesNotContain("atomic", text);
                Assert.DoesNotContain("cmpxchg", text);
                LLVMValueRef shared = module.GetNamedFunction("shared");
                Assert.Contains("region.counts = alloca [4 x i8]", shared.PrintToString());
                Assert.Contains("owners.retain", shared.PrintToString());
                Assert.Contains("owners.release", shared.PrintToString());
                Assert.Contains("region.cursor", module.GetNamedFunction("chain").PrintToString());
                Assert.Contains("owners.overflow", shared.PrintToString());
                Assert.Contains("owners.underflow", shared.PrintToString());
                Assert.Contains("region.capacity", shared.PrintToString());
                Assert.Contains("region.counts = alloca [3 x i8]", module.GetNamedFunction("cycles").PrintToString());
                Assert.DoesNotContain("region.counts", module.GetNamedFunction("transfer").PrintToString());
                Assert.Contains("region.objects = alloca [2 x", module.GetNamedFunction("transfer").PrintToString());
                Assert.DoesNotContain("region.counts", module.GetNamedFunction("mixed").PrintToString());
                Assert.DoesNotContain("region.counts", module.GetNamedFunction("unique").PrintToString());
                Assert.DoesNotContain("region.counts", module.GetNamedFunction("temporary").PrintToString());
                Assert.DoesNotContain("alloca ptr", module.GetNamedFunction("aliases").PrintToString());
                module.DataLayout = $"e-p:{bits}:{bits}-i64:{bits}";
                LLVMTypeRef group = module.GetNamedFunction("cycles").EntryBasicBlock.FirstInstruction.AllocatedType;
                Assert.AreEqual(6UL * 3 * (ulong) (bits / 8), module.DataLayoutObject.ABISizeOfType(group));
                using LLVMPassBuilderOptionsRef options = LLVMPassBuilderOptionsRef.Create();
                Assert.IsTrue(module.TryRunPasses("default<O2>", default, options, out string passError), passError);
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out error), error);
                string optimized = module.PrintToString();
                Assert.DoesNotContain("malloc", optimized);
                Assert.DoesNotContain("atomic", optimized);
                Assert.DoesNotContain("alloca", module.GetNamedFunction("aliases").PrintToString());
            }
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
