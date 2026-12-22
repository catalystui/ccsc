using System;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

using LLVMSharp.Interop;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task StructureValuesMatchRoslyn(string optimization) {
            string source = ProgramFile("Structures.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "values.obj" : "values.o");
            string ir = PathInOutput("values.ll");
            Assert.AreEqual(0, await Program.Main([ source, optimization, "--emit-ir", ir, "-o", obj ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            Assert.AreEqual("", module.DataLayout);
            Assert.DoesNotContain("ccsc.heap", module.GetNamedFunction("History").PrintToString());
            Assert.Contains("region.objects", module.GetNamedFunction("History").PrintToString());
            Assert.Contains("ccsc.heap.acquire", module.GetNamedFunction("Chain").PrintToString());
            Assert.Contains("alloca { i8, i64, { i32, i32 }, { i8 } }", module.GetNamedFunction("Values").PrintToString());
            foreach (int bits in new[] {
                32, 64
            }) {
                module.DataLayout = $"e-p:{bits}:{bits}-i64:{bits}";
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
                LLVMValueRef slot = module.GetNamedFunction("Values").EntryBasicBlock.FirstInstruction;
                while (slot.Handle != 0 && slot.Name != "record") {
                    slot = slot.NextInstruction;
                }
                Assert.AreNotEqual(IntPtr.Zero, slot.Handle);
                LLVMTypeRef record = slot.AllocatedType;
                Assert.AreEqual((ulong) (bits / 8), module.DataLayoutObject.OffsetOfElement(record, 1));
                Assert.AreEqual(bits == 32 ? 24UL : 32UL, module.DataLayoutObject.ABISizeOfType(record));
            }
            CSharpCompilation compilation = CSharpCompilation.Create("StructureOracle", [ CSharpSyntaxTree.ParseText(File.ReadAllText(source)) ],
                [ MetadataReference.CreateFromFile(typeof(object).Assembly.Location) ], new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            using MemoryStream image = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            Type oracle = System.Reflection.Assembly.Load(image.ToArray()).GetType("Structures")!;
            string caller = PathInOutput("compare.c");
            using (StreamWriter writer = File.CreateText(caller)) {
                writer.WriteLine("int main(void) {");
                foreach (string name in new[] {
                    "Values", "Share", "Order", "History", "Chain", "Identity", "Overlap"
                }) {
                    Func<int, int> run = oracle.GetMethod(name)!.CreateDelegate<Func<int, int>>();
                    writer.WriteLine($"extern int {name}(int);");
                    foreach (int n in new[] {
                        -1, 0, 1, 2, 3, 7, 16, 63, 128, 4096
                    }) {
                        writer.WriteLine($"if ({name}({n}) != {run(n)}) return __LINE__;");
                    }
                }
                writer.WriteLine("return 0; }");
            }
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task MemberValuesMatchRoslyn(string optimization) {
            await CompareValues("Members", optimization, [ "Calculate", "Primitive", "Update", "Order", "Condition", "Nested", "Aliases" ]);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task ClassValuesMatchRoslyn(string optimization) {
            await CompareValues("Classes", optimization, [ "Primitive", "Structure", "Add", "Count", "Factory", "Alias", "SnapshotValue", "Ordered", "Different", "Repeated", "Guard", "Composition", "Copies", "Effects" ]);
            string ir = File.ReadAllText(PathInOutput("values.ll"));
            Assert.DoesNotContain("ccsc.heap", ir);
            foreach (string name in new[] {
                "Add", "Alias", "Count", "Different", "Repeated"
            }) {
                int start = ir.IndexOf($"define i32 @{name}(", StringComparison.Ordinal);
                Assert.IsTrue(start >= 0);
                string body = ir[start..ir.IndexOf("\n}", start, StringComparison.Ordinal)];
                Assert.DoesNotContain("object.frame", body);
                Assert.DoesNotContain("call void", body);
            }
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task InterfaceDispatchMatchesRoslyn(string optimization) {
            await CompareValues("Specialization", optimization, [ "Constructor", "Overloads", "Conversion", "Nested", "Virtual" ]);
            await CompareValues("Generics", optimization, [ "Arithmetic", "Standard", "Numeric", "Extremes", "Contracts", "Instances", "Nested", "Recursive", "Overloads", "Addresses" ]);
            Assert.DoesNotContain("Unused", File.ReadAllText(PathInOutput("values.ll")));
            await CompareValues("Interfaces", optimization, [ "Direct", "Factory", "Either", "Identity", "Explicit", "Diamond", "Dynamic", "Value", "Remap", "Ownership", "Overloads" ]);
            Assert.DoesNotContain("ccsc.heap", File.ReadAllText(PathInOutput("values.ll")));
            string ir = PathInOutput("backend.ll");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "backend.obj" : "backend.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Backends.cs"), optimization, "--emit-ir", ir, "-o", obj ]));
            Assert.DoesNotContain("unreachable_renderer", File.ReadAllText(ir));
            string caller = PathInOutput("backend.c");
            File.WriteAllText(caller, """
                                      extern int Static(int,int), Runtime(int,int);
                                      int main(void) {
                                          return Static(3,4) != 7 || Runtime(3,4) != 1927 || Runtime(4,3) != 2572;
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
        public async Task PolymorphicStorageMatchesRoslyn(string optimization) {
            await CompareValues("Polymorphism", optimization, [ "Exact", "Either", "Other", "Once", "Multi", "Mixed", "History" ]);
            string ir = File.ReadAllText(PathInOutput("values.ll"));
            Assert.DoesNotContain("ccsc.heap", ir);
            Assert.Contains("dispatch.true", ir);
            await CompareValues("Construction", optimization, [ "Read", "Nested" ]);
            await CompareValues("VirtualRegions", optimization, [ "Sum", "SumInterface", "GenericSum" ]);
            Assert.Contains("ccsc.heap.release", File.ReadAllText(PathInOutput("values.ll")));
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task InheritanceMatchesRoslyn(string optimization) {
            await CompareValues("Inheritance", optimization, [ "Add", "Dispatch", "Identity", "Construct", "Factory", "Implicit", "Ownership", "Hiding", "Reassign" ]);
            string ir = File.ReadAllText(PathInOutput("values.ll"));
            Assert.Contains("@ccsc.dispatch = private constant", ir);
            Assert.DoesNotContain("ccsc.heap", ir);
            await CompareValues("Choice", optimization, [ "Choose" ]);
            ir = File.ReadAllText(PathInOutput("values.ll"));
            Assert.DoesNotContain("@ccsc.dispatch", ir);
            Assert.Contains("dispatch.true", ir);
            Assert.DoesNotContain("Missing", ir);
            Assert.DoesNotContain("Uncalled", ir);
            Assert.DoesNotContain("ccsc.heap", ir);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task BoundedGenerationsMatchRoslyn(string optimization) {
            await CompareValues("Generations", optimization, [ "Chains" ]);
            string ir = File.ReadAllText(PathInOutput("values.ll"));
            Assert.DoesNotContain("ccsc.heap", ir);
            Assert.Contains("result.items", ir);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task InferredLifetimesMatchRoslyn(string optimization) {
            await CompareValues("Automatic", optimization, [ "Extract", "Select", "Replace", "Share", "Recurse", "Cycle" ]);
            string ir = File.ReadAllText(PathInOutput("values.ll"));
            Assert.DoesNotContain("ccsc.heap", ir);
            Assert.DoesNotContain("ccsc.monitor", ir);
            Assert.Contains("define internal void @\"ccsc.Automatic.Child$", ir);
        }
        
        private async Task CompareValues(string program, string optimization, string[] names) {
            string source = ProgramFile(program + ".cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "values.obj" : "values.o");
            string ir = PathInOutput("values.ll");
            Assert.AreEqual(0, await Program.Main([ source, optimization, "--emit-ir", ir, "-o", obj ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            Assert.AreEqual("", module.DataLayout);
            foreach (int bits in new[] {
                32, 64
            }) {
                module.DataLayout = $"e-p:{bits}:{bits}-i64:{bits}";
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
            }
            CSharpCompilation compilation = CSharpCompilation.Create(program + "Oracle", [ CSharpSyntaxTree.ParseText(File.ReadAllText(source)) ],
                [ MetadataReference.CreateFromFile(typeof(object).Assembly.Location) ], new(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            using MemoryStream image = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            Type oracle = System.Reflection.Assembly.Load(image.ToArray()).GetType(program)!;
            string caller = PathInOutput("compare.c");
            using (StreamWriter writer = File.CreateText(caller)) {
                writer.WriteLine("int main(void) {");
                Random random = new(817);
                foreach (string name in names) {
                    Func<int, int, int> run = oracle.GetMethod(name)!.CreateDelegate<Func<int, int, int>>();
                    writer.WriteLine($"extern int {name}(int, int);");
                    foreach (int x in new[] {
                        int.MinValue, -1, 0, 1, int.MaxValue
                    }.Concat(Enumerable.Range(0, 128).Select(_ => random.Next(int.MinValue, int.MaxValue)))) {
                        int y = random.Next(int.MinValue, int.MaxValue);
                        writer.WriteLine($"if ({name}({x}, {y}) != {run(x, y)}) return 1;");
                    }
                }
                writer.WriteLine("return 0; }");
            }
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task GeometryMatchesRoslyn(string optimization) {
            string source = ProgramFile("Geometry.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "geometry.obj" : "geometry.o");
            string ir = PathInOutput("geometry.ll");
            Assert.AreEqual(0, await Program.Main([ source, optimization, "--emit-ir", ir, "-o", obj ]));
            Assert.DoesNotContain("ccsc.heap", File.ReadAllText(ir));
            CSharpCompilation compilation = CSharpCompilation.Create("GeometryOracle", [ CSharpSyntaxTree.ParseText(File.ReadAllText(source)) ],
                [ MetadataReference.CreateFromFile(typeof(object).Assembly.Location) ], new(OutputKind.DynamicallyLinkedLibrary));
            using MemoryStream image = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            Type oracle = System.Reflection.Assembly.Load(image.ToArray()).GetType("Geometry")!;
            string caller = PathInOutput("geometry.c");
            using (BinaryWriter data = new(File.Create(PathInOutput("pairs.bin"))))
            using (StreamWriter writer = File.CreateText(caller)) {
                writer.WriteLine("""
                                 #include <stdio.h>
                                 #include <string.h>
                                 #include <math.h>
                                 int main(void) {
                                     FILE *pairs = fopen("pairs.bin", "rb");
                                     if (!pairs) return 1;
                                 """);
                double[] edges = [
                    0.0, -0.0, 1, -1, 2, -2, double.Epsilon, -double.Epsilon, double.MaxValue, double.MinValue,
                    double.PositiveInfinity, double.NegativeInfinity, double.NaN, float.Epsilon, -float.Epsilon, float.MaxValue, float.MinValue
                ];
                Compare<int>("int", [ 0, 1, -1, 2, -2, int.MinValue, int.MaxValue, 65535, -65536 ], data.Write);
                Compare<double>("double", edges, data.Write);
                Compare<float>("float", edges.Select(n => (float) n).ToArray(), data.Write);
                writer.WriteLine("return fclose(pairs); }");
                
                void Compare<T>(string type, T[] boundaries, Action<T> write) where T : unmanaged {
                    foreach (System.Reflection.MethodInfo method in oracle.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)) {
                        if (method.ReturnType != typeof(T) || method.Name == "Stress") {
                            continue;
                        }
                        Func<T, T, T> run = method.CreateDelegate<Func<T, T, T>>();
                        Random random = new(817);
                        byte[] bytes = new byte[Marshal.SizeOf<T>()];
                        T Next() {
                            random.NextBytes(bytes);
                            return MemoryMarshal.Read<T>(bytes);
                        }
                        const int COUNT = 16384;
                        for (int i = 0; i < COUNT; ++i) {
                            bool edge = i < boundaries.Length * boundaries.Length;
                            T a = edge ? boundaries[i / boundaries.Length] : Next();
                            T b = edge ? boundaries[i % boundaries.Length] : Next();
                            write(a);
                            write(b);
                            write(run(a, b));
                        }
                        string nan = type == "int" ? "" : " && !(isnan(actual) && isnan(v[2]))";
                        writer.WriteLine($$"""
                                           extern {{type}} {{method.Name}}({{type}}, {{type}});
                                           for (int i = 0; i < {{COUNT}}; i++) {
                                               {{type}} v[3];
                                               if (fread(v, sizeof(v), 1, pairs) != 1) return 2;
                                               {{type}} actual = {{method.Name}}(v[0], v[1]);
                                               if (memcmp(&actual, v + 2, sizeof(actual)){{nan}}) {
                                                   fprintf(stderr, "{{method.Name}} pair %d\n", i);
                                                   return 3;
                                               }
                                           }
                                           """);
                    }
                }
            }
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task VirtualWorkerCapture(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "worker.obj" : "worker.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("VirtualWorkers.cs"), optimization, "-o", obj ]));
            string caller = PathInOutput("workers.c");
            File.WriteAllText(caller, """
                                      extern int Capture(int), MonitorAlias(int), Inherited(int), InterfaceCapture(int), InterfaceMonitor(int), GenericCapture(int);
                                      int main(void) {
                                          for (int i = -128; i < 128; i++) {
                                              int expected = i > 0 ? 3 : 7;
                                              if (GenericCapture(i) != i || InterfaceMonitor(i) != expected + 1 || InterfaceCapture(i) != expected || Capture(i) != expected || MonitorAlias(i) != 2 * expected + 1 || Inherited(i) != i + 4) return 1;
                                          }
                                          return 0;
                                      }
                                      """);
            if (optimization == "-O2" && Environment.GetEnvironmentVariable("CCSC_DISPATCH_IR") is { Length: > 0 } directory) {
                File.Copy(caller, Path.Combine(directory, "Virtual.c"), true);
            }
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task InheritedWorkerMonitor() {
            string source = PathInOutput("InheritanceWorker.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "workers.obj" : "workers.o");
            File.WriteAllText(source, """
                                      using System.Threading;
                                      abstract class Work {
                                          public int X;
                                          public abstract void Step();
                                      }
                                      sealed class Derived : Work {
                                          public override void Step() { lock (this) { X += 11; } }
                                      }
                                      public class Program {
                                          public static int Run(int n) {
                                              Derived d = new Derived { X = n };
                                              Work a = d;
                                              Thread t = new(a.Step);
                                              t.Start();
                                              lock (d) { d.X++; }
                                              t.Join();
                                              return d.X;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "-O2", "-o", obj ]));
            string caller = PathInOutput("workers.c");
            File.WriteAllText(caller, "extern int Run(int); int main(void) { for (int i = 0; i < 500; i++) if (Run(i) != i + 12) return 1; return 0; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task SeparateWorkerProperties() {
            string source = PathInOutput("Workers.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "workers.obj" : "workers.o");
            File.WriteAllText(source, """
                                      using System.Threading;
                                      public class Worker {
                                          private int Value { get; set; }
                                          private void Advance() => Value++;
                                          public static int Pair(int n) {
                                              Worker a = new() { Value = n };
                                              Worker b = new() { Value = n + 3 };
                                              Thread x = new(a.Advance);
                                              Thread y = new(b.Advance);
                                              x.Start();
                                              y.Start();
                                              y.Join();
                                              x.Join();
                                              return a.Value + b.Value;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "-O2", "-o", obj ]));
            string caller = PathInOutput("workers.c");
            File.WriteAllText(caller, "extern int Pair(int); int main(void) { return Pair(10) != 25; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task WorkerStorageIsDemandDriven() {
            string source = PathInOutput("Storage.cs"), ir = PathInOutput("storage.ll");
            string program = """
                             #nullable enable
                             using System.Threading;
                             internal class Node {
                                 internal Node? Next;
                                 internal int Value;
                             }
                             public static class Storage {
                                 private static int count;
                                 private static void Build() {
                                     int n = Volatile.Read(ref count);
                                     Node? head = null;
                                     while (n > 0) {
                                         head = new Node { Next = head, Value = n-- };
                                     }
                                     int total = 0;
                                     while (head != null) {
                                         total += head.Value;
                                         head = head.Next;
                                     }
                                     Volatile.Write(ref count, total);
                                 }
                                 private static void Run() {
                                     Thread worker = new(Build);
                                     worker.Start();
                                     worker.Join();
                                 }
                                 public static int Direct(int value) => value + 1;
                             }
                             """;
            File.WriteAllText(source, program);
            Assert.AreEqual(0, await Program.Main([ source, "--ir-only", "-o", ir ]));
            string direct = File.ReadAllText(ir);
            Assert.DoesNotContain("ccsc.thread", direct);
            Assert.DoesNotContain("ccsc.heap", direct);
            Assert.DoesNotContain("ccsc.atomic", direct);
            File.WriteAllText(source, program.Replace("=> value + 1;", "{ Volatile.Write(ref count, value); Run(); return Volatile.Read(ref count); }"));
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "storage.obj" : "storage.o");
            Assert.AreEqual(0, await Program.Main([ source, "-O2", "--emit-ir", ir, "-o", obj ]));
            string worker = File.ReadAllText(ir);
            Assert.Contains("ccsc.thread", worker);
            Assert.Contains("ccsc.heap", worker);
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, "extern int Direct(int); int main(void) { return Direct(0) || Direct(4096) != 8390656; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task AlternativeStartsAndNestedAcquisition(string optimization) {
            string source = PathInOutput("choices.cs"), ir = PathInOutput("choices.ll");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "choices.obj" : "choices.o");
            File.WriteAllText(source, """
                                      using System.Threading;
                                      class Box {
                                          internal double Value;
                                          internal void Add() { Value++; }
                                          internal void Work() {
                                              Monitor.Enter(this);
                                              lock (this) {
                                                  Value++;
                                                  Monitor.Pulse(this);
                                              }
                                              Monitor.Exit(this);
                                          }
                                      }
                                      public class Example {
                                          private static void Finish(Thread worker) => worker.Join();
                                          public static int Run(int n) {
                                              Box a = new Box();
                                              Box b = new Box();
                                              Thread t = new(a.Add);
                                              lock (a) { a.Value = 1; }
                                              if (n < 0) {
                                                  if (n == -1) { return 7; }
                                                  t.Start();
                                              } else {
                                                  t.Start();
                                              }
                                              b.Value++;
                                              Finish(t);
                                              lock (a) { a.Value++; }
                                              Thread u = new(a.Work);
                                              u.Start();
                                              u.Join();
                                              return a.Value == 4 && b.Value == 1 ? 1 : 0;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, optimization, "--emit-ir", ir, "-o", obj ]));
            string text = File.ReadAllText(ir);
            Assert.AreEqual(2, text.Split("call void @ccsc.monitor.Enter(").Length);
            Assert.DoesNotContain("ccsc.monitor.Pulse", text);
            Assert.DoesNotContain("ccsc.heap", text);
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, "extern int Run(int); int main(void) { return Run(-1)!=7 || Run(-2)!=1 || Run(0)!=1; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task NestedWaitReacquiresBeforeRelease() {
            string source = PathInOutput("nested.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "nested.obj" : "nested.o");
            if (OperatingSystem.IsMacOS() && !OperatingSystem.IsMacOSVersionAtLeast(14, 4)) {
                Assert.Inconclusive("Address waits require macOS 14.4.");
            }
            File.WriteAllText(source, """
                                      using System.Threading;
                                      class Box {
                                          internal int Phase;
                                          internal void Wake() {
                                              lock (this) {
                                                  while (Phase == 0) Monitor.Wait(this);
                                                  Phase = 2;
                                                  Monitor.Pulse(this);
                                                  Monitor.Pulse(this);
                                                  Phase = 3;
                                              }
                                          }
                                      }
                                      public class Example {
                                          public static int Run() {
                                              Box a = new Box();
                                              Thread t = new(a.Wake);
                                              lock (a) { Monitor.PulseAll(a); }
                                              t.Start();
                                              Monitor.Enter(a);
                                              lock (a) {
                                                  a.Phase = 1;
                                                  Monitor.Pulse(a);
                                                  while (a.Phase == 1) Monitor.Wait(a);
                                              }
                                              int result = a.Phase;
                                              Monitor.Exit(a);
                                              t.Join();
                                              return result;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "-O2", "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, "extern int Run(void); int main(void) { for(int i=0;i<256;i++) if(Run()!=3)return 1; return 0; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task LocalDispatchDoesNotPullInProviders() {
            string source = PathInOutput("local.cs"), ir = PathInOutput("local.ll");
            File.WriteAllText(source, """
                                      using System;
                                      class Box {
                                          internal int Value;
                                          internal void Add() => Value++;
                                      }
                                      public class Local {
                                          public static int Run() {
                                              Box gate = new();
                                              Box target = new Box();
                                              Action add = target.Add;
                                              lock (gate) {
                                                  gate.Value = 1;
                                                  add();
                                              }
                                              return gate.Value + target.Value;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "--ir-only", "-o", ir ]));
            string text = File.ReadAllText(ir);
            Assert.DoesNotContain("ccsc.monitor.", text);
            Assert.DoesNotContain("ccsc.thread.", text);
            Assert.DoesNotContain("ccsc.heap.", text);
        }
        
        [TestMethod]
        public async Task BranchReleaseKeepsWorkerJoin() {
            string source = PathInOutput("branch.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "branch.obj" : "branch.o");
            File.WriteAllText(source, """
                                      using System.Threading;
                                      class Box {
                                          internal int Value;
                                          internal void Run() { lock (this) { Value++; } }
                                      }
                                      public class Local {
                                          public static int Run() {
                                              Box b = new Box();
                                              Thread t = new(b.Run);
                                              t.Start();
                                              for (int i = 0; i < 3; i++) {
                                                  lock (b) {
                                                      if (i == 0) continue;
                                                      if (i == 2) break;
                                                      b.Value++;
                                                  }
                                              }
                                              t.Join();
                                              b.Run();
                                              return b.Value;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "-O2", "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, "extern int Run(void); int main(void) { return Run() != 3; }");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow("x86_64-pc-windows-msvc", "SleepConditionVariableSRW", "WakeConditionVariable")]
        [DataRow("aarch64-unknown-linux-gnu", "syscall", "i64 98,")]
        [DataRow("x86_64-unknown-linux-gnu", "syscall", "i64 202,")]
        [DataRow("arm64-apple-darwin", "os_sync_wait_on_address_with_timeout", "os_sync_wake_by_address_any")]
        public async Task MonitorBindingUsesTargetAbi(string triple, string wait, string wake) {
            string ir = PathInOutput("dispatch.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Dispatch.cs"), "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            string portable = module.PrintToString();
            Assert.Contains("@ccsc.monitor.Wait", portable);
            Assert.DoesNotContain("ccsc.heap", portable);
            Assert.DoesNotContain("@" + wait, portable);
            module.Target = triple;
            Type emitter = typeof(Program).Assembly.GetType("Catalyst.CCSC.Backend.ObjectEmitter")!;
            emitter.GetMethod("BindThreads", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [ module, triple, 8u ]);
            Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
            string bound = module.PrintToString();
            Assert.Contains("@" + wait, bound);
            Assert.Contains(wake, bound);
            if (Environment.GetEnvironmentVariable("CCSC_DISPATCH_IR") is { Length: > 0 } directory) {
                File.WriteAllText(Path.Combine(directory, triple + ".ll"), bound);
                Assert.AreEqual(0, await Program.Main([ ProgramFile("VirtualWorkers.cs"), "--ir-only", "-o", ir ]));
                using LLVMModuleRef workers = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
                workers.Target = triple;
                emitter.GetMethod("BindThreads", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .Invoke(null, [ workers, triple, 8u ]);
                Assert.IsTrue(workers.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out error), error);
                File.WriteAllText(Path.Combine(directory, "virtual-" + triple + ".ll"), workers.PrintToString());
            }
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task MonitorHandoffAndBranchJoins(string optimization) {
            if (OperatingSystem.IsMacOS() && !OperatingSystem.IsMacOSVersionAtLeast(14, 4)) {
                Assert.Inconclusive("Address waits require macOS 14.4.");
            }
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "dispatch.obj" : "dispatch.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Dispatch.cs"), optimization, "-o", obj ]));
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, """
                                      #include <stdint.h>
                                      extern int Forward(void), Bounded(int), Broadcast(void), Contend(int), Pump(int), Choose(int), Narrow(int);
                                      int main(void) {
                                          if (Forward() != 2) return 5;
                                          unsigned seed = 1847;
                                          for (int i = 0; i < 24; ++i) {
                                              seed = seed * 1664525u + 1013904223u;
                                              int n = i ? (int)(seed % 256) : 0;
                                              if (Bounded(n) != n || Bounded(-n) != n) return 6;
                                              if (Broadcast() != 4 || Contend(n) != 3*n) return 1;
                                              if (Pump(n) != 28*(n/8)+(n%8)*(n%8-1)/2) return 2;
                                              if (Choose(n) != 2*n || Choose(-n) != -2*n) return 3;
                                              int value = (int)(seed >> 16) - 32768;
                                              if (Narrow(value) != (uint8_t)value + value) return 4;
                                          }
                                          return 0;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow("x86_64-pc-windows-msvc", "CreateThread", "WaitForSingleObject")]
        [DataRow("aarch64-unknown-linux-gnu", "pthread_create", "pthread_join")]
        [DataRow("arm64-apple-darwin", "pthread_create", "pthread_join")]
        public async Task WorkerBindingUsesTargetAbi(string triple, string start, string join) {
            string ir = PathInOutput("portable.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Threads.cs"), "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            module.DataLayout = "e-p:32:32-i64:32";
            Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
            module.DataLayout = "e-p:64:64-i64:64";
            module.Target = triple;
            Type emitter = typeof(Program).Assembly.GetType("Catalyst.CCSC.Backend.ObjectEmitter")!;
            emitter.GetMethod("BindThreads", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [ module, triple, 8u ]);
            Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out error), error);
            string text = module.PrintToString();
            Assert.Contains("@" + start + "(", text);
            Assert.Contains("@" + join + "(", text);
            Assert.Contains("call void @llvm.trap", text);
            if (start == "CreateThread") {
                Assert.Contains("call i32 @CloseHandle", text);
                Assert.Contains("define internal i32 @ccsc.thread.entry", text);
            } else {
                Assert.Contains("define internal ptr @ccsc.thread.entry", text);
                Assert.Contains(triple.Contains("linux") ? "@pthread_join(i64" : "@pthread_join(ptr", text);
            }
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task JoinedWorkersExecute(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "threads.obj" : "threads.o");
            string ir = PathInOutput("threads.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Threads.cs"), optimization, "--emit-ir", ir, "-o", obj ]));
            string text = File.ReadAllText(ir);
            foreach (string part in new[] {
                "ccsc.thread.start", "ccsc.thread.join", "atomicrmw add", "cmpxchg", "fence seq_cst", "acquire", "release"
            }) {
                Assert.Contains(part, text);
            }
            foreach (string part in new[] {
                "pthread_", "CreateThread", "ccsc.heap", "target triple", "target datalayout"
            }) {
                Assert.DoesNotContain(part, text);
            }
            string caller = PathInOutput("caller.c");
            File.WriteAllText(caller, """
                                      #include <stdint.h>
                                      extern int Repeat(int), Transfer(int), Graph(int), Shared(int), Pair(int), Private(int);
                                      extern int64_t Atomic(int64_t);
                                      int main(void) {
                                          if (Repeat(0) || Repeat(40) != 80 || Private(4) != 5) return 1;
                                          if (Atomic(4294967296LL) != 4294967306LL) return 2;
                                          unsigned seed = 17;
                                          for (int i = 0; i < 40; ++i) {
                                              seed = seed * 1664525u + 1013904223u;
                                              int n = (int)(seed % 4097);
                                              if (Pair(n) != 4*n+2 || Shared(n) != 3*n || Transfer(n) != 2*n || Graph(n) != 2*n) return 3;
                                          }
                                          return 0;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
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
            foreach (int bits in new[] {
                32, 64
            }) {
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
        [DataRow("struct S { public int x; } class C { S s; static ref int Leak() { C c = new C(); return ref c.s.x; } }", "interior address", "CCSC1002")]
        [DataRow("class C { public int x; } struct S { C value; static int F() { S s=default; return s.value.x; } }", "non-null", "CCSC1002")]
        [DataRow("class C {} struct S { C value; static void Set(ref S s, S v) { s=v; } static void Leak(ref S s) { Set(ref s,new S { value=new C() }); } }", "borrowed structure", "CCSC1002")]
        [DataRow("struct S { int x; static int* Leak() { S value = default; return &value.x; } }", "interior address", "CCSC1002")]
        [DataRow("struct S { S Child; }", "cycle", "CS0523")]
        [DataRow("struct S { static bool Match(S s) => s is S; }", "Runtime type tests", "CCSC1001")]
        [DataRow("struct S { static ref int Bad() { S value=default; return ref value.x; } int x; }", "local", "CS9092")]
        [DataRow("struct S { public C Root; } class C { C next; static C Build(int n){ C h=null; while(n-->0) h=new C {next=h}; return h; } static S Empty() => default; static void Bad(int n){ S s=Empty(); while(n-->0) { C h=Build(n); s.Root=h; } } }", "embedded references may survive", "CCSC1002")]
        [DataRow("struct S { int* p; }", "Structure fields", "CCSC1001")]
        [DataRow("class C { int x; ref int P => ref x; ref int this[C c] => ref c.P; static ref int F(C c){ C a=new(); return ref c[a]; } }", "interior address", "CCSC1002")]
        [DataRow("class C { int x; ref int P => ref x; static ref int Pass(C c)=>ref c.P; static ref int F(){ C c=new(); return ref Pass(c); } }", "interior address", "CCSC1002")]
        [DataRow("class C { int x; public static implicit operator int(C c)=>c.x; static int F(){ C c=null; return c; } }", "non-null", "CCSC1002")]
        [DataRow("class C { int x; C P { set=>x=value.x; } void F(){ C c=null; P=c; } }", "non-null", "CCSC1002")]
        [DataRow("class C { C P { get; set; } static void Bad(C c) { c.P=new C(); } }", "borrowed property", "CCSC1002")]
        [DataRow("using System.Threading; class C { int x; int this[int i] { get=>x; set=>x=value; } void W(){this[1]++;} static void F(){ C c=new(); Thread t=new(c.W); t.Start(); c.x++; t.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; public static implicit operator int(C c)=>c.x; void W(){x++;} static void F(){ C c=new(); Thread t=new(c.W); t.Start(); int n=c; t.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("class C { int x; ref int P => ref x; static ref int F() { C c=new(); return ref c.P; } }", "interior address", "CCSC1002")]
        [DataRow("class C { int X { get; init; } void F(){ X=1; } }", "Init-only", "CS8852")]
        [DataRow("class C { int X { get; } void F(){ X=1; } }", "read only", "CS0200")]
        [DataRow("using System.Threading; class C { int X {get;set;} void W(){X++;} static void F(){ C c=new(); Thread t=new(c.W); t.Start(); c.X++; t.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("struct S { static int X { get; set; } }", "Automatic properties", "CCSC1001")]
        [DataRow("struct S { static int F() => sizeof(S); }", "sizeof", "CCSC1001")]
        [DataRow("struct S { static void F() { S* p = stackalloc S[1]; } }", "stackalloc", "CCSC1001")]
        [DataRow("struct S { [CCSC.NativeExport(\"leak\")] static S Leak() => default; }", "native signatures", "CCSC1001")]
        [DataRow("struct S { [CCSC.NativeImport(\"pass\")] static extern void Pass(ref S s); }", "native signatures", "CCSC1001")]
        [DataRow("public struct S { public static S Leak() => default; }", "native signatures", "CCSC1001")]
        [DataRow("struct S { static void F(S? s) {} }", "Nullable structures", "CCSC1001")]
        [DataRow("struct S { static void F(S[] s) {} }", "Arrays of structures", "CCSC1001")]
        [DataRow("struct S { static object Box(S s) => s; }", "Conversions", "CCSC1001")]
        [DataRow("sealed class A {} class B : A {}", "sealed type", "CS0509")]
        [DataRow("abstract class A { public abstract void F(); } class B : A {}", "abstract member", "CS0534")]
        [DataRow("class A { public void F(){} } class B:A { public override void F(){} }", "not marked virtual", "CS0506")]
        [DataRow("class A { public virtual int F()=>1; } class B:A {public sealed override int F()=>2;} class C:B {public override int F()=>3;}", "sealed", "CS0239")]
        [DataRow("abstract class A {} class B { static A F()=>new A(); }", "abstract type", "CS0144")]
        [DataRow("class A {} class B:A { static B F(A a)=>(B)a; }", "conversion", "CCSC1001")]
        [DataRow("using System.Threading; abstract class A { public int X; public abstract void Step(); } class B:A { public override void Step(){ X++; } static void F(){B b=new B(); A a=b; Thread t=new(a.Step);t.Start();b.X++;t.Join();} }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; abstract class W { public int X; public abstract void Run(); } class A:W {public override void Run(){}} class B:W {public override void Run(){X++;} static void F(bool b){W w=b?new A():new B();Thread t=new(w.Run);t.Start();w.X++;t.Join();}}", "unsynchronized", "CCSC1004")]
        [DataRow("class N {public int X;} abstract class A {public abstract N Child {get;set;}} class B:A { public override N Child {get;set;} static int F(){A a=new B(); N n=a.Child;return n.X;} }", "non-null", "CCSC1002")]
        [DataRow("interface I { int Run() => 3; }", "abstract instance", "CCSC1001")]
        [DataRow("interface I {} class C { [CCSC.NativeImport(\"accept\")] static extern void Accept(I value); }", "internal by-value", "CCSC1001")]
        [DataRow("interface I<T> {} class C { static void M<T>() where T:struct {} static void F()=>M<C>(); }", "non-nullable value type", "CS0453")]
        [DataRow("class B { public int M()=>1; } class D:B { public new int M()=>2; } class C { static int Get<T>(T x) where T:B => x.M(); public static int F()=>Get(new D()); }", "change the bound", "CCSC1001")]
        [DataRow("struct Box<T> {} class C { static void M<T>()=>M<Box<T>>(); public static void F()=>M<int>(); }", "Expanding generic", "CCSC1001")]
        [DataRow("using System.Numerics; class C { static T Narrow<T>(int i) where T:INumber<T> => T.CreateChecked(i); public static byte F(int i)=>Narrow<byte>(i); }", "Cannot preserve", "CCSC1001")]
        [DataRow("interface I {} struct S:I {} class C {static I Get()=>new S();}", "boxing", "CCSC1001")]
        [DataRow("abstract class S : System.Exception {}", "single inheritance", "CCSC1001")]
        [DataRow("struct S { int x; S(int a) { int b; x=b; } }", "unassigned", "CS0165")]
        [DataRow("class C {} struct S { C value; static void Leak(ref S s) { s.value = new C(); } }", "borrowed structure", "CCSC1002")]
        [DataRow("class C {} struct S { C value; static void F(S* p) {} }", "embedded object", "CCSC1002")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(bool b){Thread t=new(W); if(b)t.Start(); t.Start(); t.Join();} }", "fresh thread", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){Monitor.Enter(this); lock(this){return;} Monitor.Exit(this);} }", "balanced release", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){while(true){Monitor.Enter(this); break; Monitor.Exit(this);}} }", "balanced release", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; void W(){x++;} static void F(bool b){C c=new C(); C d=new C(); C alias=b?d:c; Thread t=new(c.W); t.Start(); alias.x++; t.Join();} }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(bool b){Thread t=new(W); t.Start(); if(b)t.Join();} }", "without Join", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(bool b){Thread t=new(W); if(b)t.Start(); t.Join();} }", "preceding Start", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(){Thread t=new(W); t.Start(); t.Join(); t.Join();} }", "preceding Start", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(){Thread t=new(W); t.Start(); bool b=t.IsAlive; t.Join();} }", "liveness", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; void W(){lock(this){x++;}} static void F(){C c=new C(); Thread t=new(c.W); t.Start(); c.x++; t.Join();} }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){Monitor.Enter(this); return; Monitor.Exit(this);} }", "balanced release", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){Monitor.Enter(this);} }", "balanced Exit", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){Monitor.Wait(this);} }", "balanced Monitor", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){lock(this){Monitor.Wait(this, 10);}} }", "balanced release", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){Monitor.TryEnter(this);} }", "conditional block", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; void W(){lock(this){x++;}} static void F(){C c=new C(); Thread t=new(c.W); t.Start(); Interlocked.Increment(ref c.x); t.Join();} }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){Monitor.Enter(this); C c = new C(); Monitor.Exit(c);} }", "balanced Exit", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; void W(){x++;} static void F(){ C c=new C(); Thread a=new(c.W), b=new(c.W); a.Start(); b.Start(); b.Join(); a.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(){ Thread t=new(W); t.Start(); } }", "join", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(){ Thread t=new(W); t.Join(); t.Start(); } }", "Start", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(bool b){ Thread t=new(W); t.Start(); if(b)return; t.Join(); } }", "without Join", "CCSC1004")]
        [DataRow("using System.Threading; class C { static void W(){} static void F(){ Thread t=new(W); t.Start(); t.Join(5); } }", "cannot escape", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; void W(){x++;} static void F(){ C c=new C(); C a=c; Thread t=new(c.W); t.Start(); a.x++; t.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { int x; void W(){M();} void M(){x++;} static void F(){ C c=new C(); Thread t=new(c.W); t.Start(); Volatile.Read(ref c.x); t.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { C next; void W(){next=null;} static void F(){ C c=new C(); Thread t=new(c.W); t.Start(); t.Join(); } }", "replacement", "CCSC1002")]
        [DataRow("using System.Threading; class C { static void F(int* p){Interlocked.Increment(ref *p);} }", "alignment", "CCSC1002")]
        [DataRow("using System.Threading; class C { static void F(){int i=0; Thread t=new(()=>i++); t.Start(); t.Join();} }", "closure capture", "CCSC1001")]
        [DataRow("class C { static C F() { C Inner(C p) => p; return new C(); } static C G() => F(); }", "closure capture", "CCSC1001")]
        [DataRow("using System.Threading; class C { int x; void W(){ x++; } static void F(){ C c=new(); C a=c; Thread t=new(a.W); Thread u=new(c.W); t.Start(); u.Start(); u.Join(); t.Join(); } }", "unsynchronized", "CCSC1004")]
        [DataRow("using System.Threading; class C { void W(){} static void F(){ C c=new(); C a=c; Thread t=new(a.W); c=new(); t.Start(); t.Join(); } }", "stable", "CCSC1002")]
        [DataRow("class C { int x; static int Read(C a) => a.x; static int Relay(C b) => Read(b); static int F() => Relay(null); }", "non-null", "CCSC1002")]
        [DataRow("class C { int x; static int F(C? a){ if(a is not null){a=null;return a.x;} return 0;} }", "non-null", "CCSC1002")]
        [DataRow("class C { int x; static int F(C? a, bool b){ C c = b ? a : new C(); return c.x; } }", "non-null", "CCSC1002")]
        [DataRow("struct S { public C item; } class C { int x; static int F(){S a=default; S b=a; a.item=new C(); return b.item.x;} }", "non-null", "CCSC1002")]
        [DataRow("struct S { public C item; } class C { int x; static int F(bool flag){S a=default; if(flag){a.item=new C();} return a.item.x;} }", "non-null", "CCSC1002")]
        [DataRow("class C { C child; int x; static int F(){C a=new(){child=new()}; C b=a; b.child=null; return a.child.x;} }", "non-null", "CCSC1002")]
        [DataRow("class C { C next; int n; static C Child(bool b){C p=new(){next=new()};if(b)p.next=null;return p.next;} static int F()=>Child(true).n; }", "non-null", "CCSC1002")]
        [DataRow("class C { C next; static C Build(int n){C h=null;while(n-->0)h=new C{next=h};return h;} static bool F(int n){C saved=null;while(n-->0){C x=Build(n);if(x!=null)saved=x.next;}return saved==null;} }", "single receiving lifetime", "CCSC1002")]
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
        [DataRow("class C { C next; static void Bad(int n) { C x=null; if(n>32)return; n=100000; for(int i=0;i<n;i++)x=new C{next=x}; } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static void Bad(int n) { C x=null; while(n-->0) { C y=new C{next=x}; if(x!=null && n>1)x.next=null; x=y; } } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static void Bad() { C a=null,b=null; for(int i=0;i<150000000;i++) { a=new C{next=a}; b=new C{next=b}; } } }", "combined object frame", "CCSC1002")]
        [DataRow("class C { static readonly C First=Second; static readonly C Second=new C(); }", "immutable object", "CCSC1001")]
        [DataRow("class C { C next; static void Link(C a,C b){ a.next=b; } static void Bad(int n) { C h=null; while(n-->0) { C a=new C(); if(h!=null)Link(a,h); C b=new C {next=a}; h=b; } } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static void Bad(int n) { C h=null; while(n-->0) { C a=new C {next=h}; C b=new C {next=a}; h=b; } } }", "Cannot bound", "CCSC1002")]
        [DataRow("class C { C next; static C Build(int n){C h=null;while(n-->0)h=new C{next=h};return h;} static int Bad(int n){C old=null; while(n-->0){C h=Build(n); if(old==h)return 1; old=h;} return 0;} }", "single receiving lifetime", "CCSC1002")]
        [DataRow("class C { C next; static C Build(int n){C h=null;while(n-->0)h=new C{next=h};return h;} static C Bad(int n){C h=Build(n);return h;} }", "single receiving lifetime", "CCSC1002")]
        [DataRow("class C { C next; static C Build(int n){C h=null;while(n-->0)h=new C{next=h};return h;} static int Bad(int n){C h=null,saved=null;while(n-->0){saved=h;h=Build(n);}return saved==h?1:0;} }", "single receiving lifetime", "CCSC1002")]
        [DataRow("class C { System.WeakReference<C> weak; }", "primitive instance field", "CCSC1001")]
        [DataRow("class C { static void F(C c) { lock (c) {} } }", "Unsupported statement", "CCSC1001")]
        [DataRow("class C { static void F() { try { new C(); } finally {} } }", "Unsupported statement", "CCSC1001")]
        [DataRow("class C { ~C() {} }", "Unsupported declaration", "CCSC1001")]
        [DataRow("class C { public static int N = 4; }", "primitive instance field", "CCSC1001")]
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
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task CompareOwnershipWithDotNet(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "stable.obj" : "stable.o");
            string[] inputs = [ ProgramFile("Stability.cs"), ProgramFile("Graphs.cs"), ProgramFile("Reachability.cs") ];
            Assert.AreEqual(0, await Program.Main([ .. inputs, optimization, "-o", obj ]));
            
            // Compile the identical source under CLR object identity and lifetime semantics.
            string oracle = """
                            namespace CCSC {
                                public sealed class NativeExportAttribute(string name) : System.Attribute {}
                            }
                            public static class Oracle {
                                public static int[] Run(int n, uint seed) => [
                                    Graphs.Check(n), Graphs.LoopScope(n), Graphs.FieldOwner(n), Graphs.Snapshots(n), Graphs.Loop(n),
                                    Graphs.NestedGraphs(n), Graphs.Bounded(n), Graphs.SeparateGroups(n), Graphs.Wrapped(n),
                                    Graphs.Overwrite(n), Graphs.RecursiveGraph(n), Graphs.Branches(n), Graphs.SlidingCycle(n), Graphs.Churn(n, seed),
                                    Stability.Projection(n), Stability.Unobserved(n), Stability.Provenance(n), Stability.Configuration(n),
                                    Stability.Observe(n, seed), Stability.Window(n, seed), Stability.Ranges(n), Stability.Copies(n, seed), Stability.RuntimeLength(n), Stability.Changing(n, seed),
                                    Stability.Packing(n), Stability.Overlap(n, seed), Stability.ResetChain(n), Reachability.Topology(n, seed), Reachability.Computed(n), Reachability.MixedRoots(n, seed), Reachability.NarrowLength(n), Reachability.SingleRoot(n, seed)
                                ];
                                public static int[] Stress(int n, uint seed) => [Stability.Window(n, seed), Stability.Observe(n, seed), Stability.Configuration(n), Stability.Changing(n, seed), Reachability.Topology(n, seed)];
                            }
                            """;
            CSharpCompilation compilation = CSharpCompilation.Create("OwnershipOracle",
                [ CSharpSyntaxTree.ParseText(File.ReadAllText(inputs[0])), CSharpSyntaxTree.ParseText(File.ReadAllText(inputs[1])), CSharpSyntaxTree.ParseText(File.ReadAllText(inputs[2])), CSharpSyntaxTree.ParseText(oracle) ],
                [ MetadataReference.CreateFromFile(typeof(object).Assembly.Location) ], new(OutputKind.DynamicallyLinkedLibrary));
            using MemoryStream image = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            Type type = System.Reflection.Assembly.Load(image.ToArray()).GetType("Oracle")!;
            Func<int, uint, int[]> reference = type.GetMethod("Run")!.CreateDelegate<Func<int, uint, int[]>>();
            Func<int, uint, int[]> stress = type.GetMethod("Stress")!.CreateDelegate<Func<int, uint, int[]>>();
            
            string caller = PathInOutput("compare.c");
            File.WriteAllText(caller, """
                                      #include <stdio.h>
                                      #include <stdint.h>
                                      #ifdef _WIN32
                                      #include <windows.h>
                                      #define WORKER DWORD WINAPI
                                      #else
                                      #include <pthread.h>
                                      #define WORKER void *
                                      #endif
                                      extern int graphs(int), loop_scope(int), field_owner(int), snapshots(int), graph_loop(int), nested_graphs(int),
                                          bounded(int), separate_groups(int), wrapped(int), overwrite(int), recursive_graph(int), branches(int), sliding_cycle(int),
                                          churn(int,unsigned), projection(int), unobserved(int), provenance(int), configuration(int), observe(int,unsigned),
                                          window(int,unsigned), ranges(int), copies(int,unsigned), runtime_length(int), changing(int,unsigned), packing(int), overlap(int,unsigned), reset_chain(int),
                                          topology(int,unsigned), computed(int), mixed_roots(int,unsigned), narrow_length(int), single_root(int,unsigned);
                                      static int results[4][5];
                                      static WORKER run(void *arg) {
                                          int k = (int)(uintptr_t)arg, n = 500000 + k;
                                          results[k][0] = window(n, k);
                                          results[k][1] = observe(n, k);
                                          results[k][2] = configuration(n);
                                          results[k][3] = changing(n, k);
                                          results[k][4] = topology(n, k);
                                          return 0;
                                      }
                                      int main(void) {
                                          if (runtime_length(INT32_MIN)!=0 || runtime_length(INT32_MAX)!=-1 || runtime_length(256)!=32640) return 3;
                                          unsigned seed = 1847;
                                          for (int i = 0; i < 4096; ++i) {
                                              seed = seed * 1664525u + 1013904223u;
                                              int n = (int)((seed >> 8) % 562) - 50;
                                              int values[] = {graphs(n),loop_scope(n),field_owner(n),snapshots(n),graph_loop(n),nested_graphs(n),bounded(n),
                                                  separate_groups(n),wrapped(n),overwrite(n),recursive_graph(n),branches(n),sliding_cycle(n),churn(n,seed),
                                                  projection(n),unobserved(n),provenance(n),configuration(n),observe(n,seed),window(n,seed),ranges(n),copies(n,seed),runtime_length(n),changing(n,seed),
                                                  packing(n),overlap(n,seed),reset_chain(n),topology(n,seed),computed(n),mixed_roots(n,seed),narrow_length(n),single_root(n,seed)};
                                              for (size_t j = 0; j < sizeof(values)/sizeof(values[0]); ++j) printf("%d%c",values[j],j+1==sizeof(values)/sizeof(values[0])?'\n':' ');
                                          }
                                      #ifdef _WIN32
                                          HANDLE threads[4];
                                          for (uintptr_t i=0;i<4;i++) if (!(threads[i]=CreateThread(NULL,0,run,(void*)i,0,NULL))) return 1;
                                          if (WaitForMultipleObjects(4,threads,TRUE,INFINITE)!=WAIT_OBJECT_0) return 2;
                                          for (int i=0;i<4;i++) CloseHandle(threads[i]);
                                      #else
                                          pthread_t threads[4];
                                          for (uintptr_t i=0;i<4;i++) if (pthread_create(&threads[i],NULL,run,(void*)i)) return 1;
                                          for (int i=0;i<4;i++) if (pthread_join(threads[i],NULL)) return 2;
                                      #endif
                                          for (int i=0;i<4;i++) printf("%d %d %d %d %d\n", results[i][0],results[i][1],results[i][2],results[i][3],results[i][4]);
                                          if (computed(INT32_MAX)!=132385 || computed(INT32_MIN)!=100000) return 4;
                                          for (unsigned s=0;s<16;s++)
                                              for (int n=1;n<=255;n++) printf("%d\n",topology(n,s));
                                          return 0;
                                      }
                                      """);
            using StringReader rows = new(await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken));
            uint seed = 1847;
            for (int i = 0; i < 4096; i++) {
                seed = unchecked(seed * 1664525u + 1013904223u);
                int n = (int) ((seed >> 8) % 562) - 50;
                Assert.AreEqual(string.Join(" ", reference(n, seed)), rows.ReadLine(), $"{optimization}, i={i}, n={n}, seed={seed}");
            }
            for (int i = 0; i < 4; i++) {
                Assert.AreEqual(string.Join(" ", stress(500000 + i, (uint) i)), rows.ReadLine(), $"Worker {i}");
            }
            // Each byte is an exact generation ID for prefixes up to 255.
            // Model the roots and aliasing without constructing a C# graph.
            for (uint initial = 0; initial < 16; initial++) {
                uint state = initial;
                int left = 0, right = 0, saved = 0;
                int[] contents = new int[256];
                for (int i = 1; i <= 255; i++) {
                    state = unchecked(state * 1664525u + 1013904223u);
                    contents[i] = i;
                    if ((state & 64) != 0) {
                        left = i;
                    }
                    if ((state & 128) != 0) {
                        right = left;
                    }
                    if (right != 0 && (state & 256) != 0) {
                        contents[right] = i;
                    }
                    if (left != 0 && (state & 512) != 0) {
                        saved = contents[left];
                        left = 0;
                    }
                    if ((state & 1024) != 0) {
                        right = 0;
                    }
                    if ((state & 2048) != 0) {
                        saved = 0;
                    }
                    int expected = contents[left] << 16 | contents[right] << 8 | saved;
                    Assert.AreEqual(expected.ToString(), rows.ReadLine(), $"{optimization}, seed={initial}, prefix={i}");
                }
            }
            Assert.IsNull(rows.ReadLine());
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task DynamicStorageAgainstDotNet(string optimization) {
            string source = ProgramFile("Heap.cs");
            string independent = ProgramFile("Independent.cs");
            string integration = ProgramFile("Integration.cs");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "heap.obj" : "heap.o");
            string ir = PathInOutput("heap.ll");
            Assert.AreEqual(0, await Program.Main([ source, independent, integration, optimization, "--emit-ir", ir, "-o", obj ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            string multiple = module.GetNamedFunction("many_domains").PrintToString();
            Assert.Contains("node.drop", multiple);
            Assert.Contains("node.enqueue", multiple);
            Assert.DoesNotContain("trace.", multiple);
            Assert.Contains("[8 x", multiple);
            string graph = module.GetNamedFunction("many_layouts").PrintToString();
            Assert.Contains("trace.next.layout", graph);
            Assert.Contains("reuse.take", graph);
            Assert.Contains("node.drop", module.GetNamedFunction("nested_owner").PrintToString());
            string borrow = module.GetNamedFunction("borrow_region").PrintToString();
            Assert.Contains("result.items = alloca [1 x", borrow);
            Assert.Contains("node.overflow", borrow);
            Assert.DoesNotContain("node.retain", graph);
            Assert.Contains("trace.sweep", module.GetNamedFunction("frame_root").PrintToString());
            Assert.Contains("heap.replacement", module.GetNamedFunction("replace_variable").PrintToString());
            string replacement = module.GetNamedFunction("replace_owner").PrintToString();
            Assert.Contains("result.items = alloca [1 x", replacement);
            Assert.DoesNotContain("ccsc.heap", replacement);
            string dag = module.GetNamedFunction("many_edges").PrintToString();
            Assert.Contains("node.enqueue", dag);
            Assert.DoesNotContain("trace.", dag);
            string sites = module.GetNamedFunction("many_sites").PrintToString();
            Assert.Contains("reuse.take", sites);
            Assert.DoesNotContain("node.retain", sites);
            Assert.DoesNotContain("trace.", sites);
            string unique = module.GetNamedFunction("node_unique").PrintToString();
            string shared = module.GetNamedFunction("node_unbounded").PrintToString();
            string bounded = module.GetNamedFunction("node_shared").PrintToString();
            Assert.Contains("[32 x", bounded);
            Assert.DoesNotContain("ccsc.heap", bounded);
            Assert.DoesNotContain("node.", bounded);
            Assert.DoesNotContain("trace.", bounded);
            string cycles = module.GetNamedFunction("node_cycles").PrintToString();
            Assert.Contains("node.drop", unique);
            Assert.DoesNotContain("node.retain", unique);
            Assert.DoesNotContain("trace.", unique);
            Assert.Contains("node.overflow", shared);
            Assert.Contains("node.underflow", shared);
            Assert.DoesNotContain("trace.", shared);
            Assert.Contains("trace.sweep", module.GetNamedFunction("node_dynamic").PrintToString());
            Assert.DoesNotContain("trace.", cycles);
            Assert.DoesNotContain("ccsc.heap", cycles);
            Assert.Contains("[32 x", cycles);
            string repeat = module.GetNamedFunction("node_repeat").PrintToString();
            Assert.Contains("[7 x", repeat);
            Assert.DoesNotContain("ccsc.heap", repeat);
            Assert.Contains("trace.sweep", module.GetNamedFunction("node_branch").PrintToString());
            Assert.Contains("reuse.take", shared);
            Assert.DoesNotContain("node.retain", cycles);
            string exact = module.GetNamedFunction("heap_exact").PrintToString();
            string stream = module.GetNamedFunction("heap_stream").PrintToString();
            Assert.Contains("call ptr @ccsc.heap.acquire", exact);
            Assert.Contains("call void @ccsc.heap.release", exact);
            Assert.Contains("heap.size.error", exact);
            Assert.DoesNotContain("reuse.", exact);
            Assert.DoesNotContain("reuse.", stream);
            Assert.DoesNotContain("heap.used", exact);
            Assert.DoesNotContain("heap.limit", exact);
            string received = module.GetNamedFunction("heap_received").PrintToString();
            Assert.Contains("heap.owner", received);
            Assert.DoesNotContain("@ccsc.heap.acquire", received);
            Assert.Contains("call void @ccsc.heap.release", received);
            Assert.DoesNotContain("heap.size.error", stream);
            Assert.Contains("heap.allocation.error", stream);
            Assert.AreEqual(IntPtr.Zero, module.FirstGlobal.Handle);
            string text = File.ReadAllText(ir);
            foreach (string absent in new[] {
                "@malloc", "@HeapAlloc", "owners.", "region.counts", "atomic", "region.search", "region.root", "global_ctors"
            }) {
                Assert.DoesNotContain(absent, text);
            }
            string oracle = """
                            namespace CCSC {
                                public sealed class NativeExportAttribute(string name) : System.Attribute {}
                            }
                            public static class HeapOracle {
                                public static int[] Run(int n, uint seed) => [
                                    Heap.Exact(n), Heap.Stream(n), Heap.Graph(n, seed), Heap.Recursive(n, 2), Heap.Both(n), Heap.Shared(n), Heap.Received(n),
                                    Heap.Sequence(n, (int)(seed % 3) - 1), Heap.Overlap(n), Heap.StreamPair(n), Heap.Batches(n, (int)(seed & 7)),
                                    Independent.Unique(n, seed), Independent.Shared(n, seed), Independent.Cycles(n, seed), Independent.Repeat(n), Independent.Branches(n, seed),
                                    Integration.Many(n, seed), Integration.Dag(n, seed), Integration.Graph(n, seed), Integration.Mixed(n, seed),
                                    Integration.Frame(n, seed), Integration.Replace(n, seed), Integration.Loops(n, seed), Integration.Nested(n, seed), Integration.Borrow(n, seed), Integration.VariableReplace(n, seed),
                                    Independent.Dynamic(n, seed), Heap.Varying(n, (int)(seed & 7)), Heap.Nested(n, (int)(seed % 3) - 1)
                                ];
                            }
                            """;
            CSharpCompilation compilation = CSharpCompilation.Create("HeapReference",
                [ CSharpSyntaxTree.ParseText(File.ReadAllText(source)), CSharpSyntaxTree.ParseText(File.ReadAllText(independent)), CSharpSyntaxTree.ParseText(File.ReadAllText(integration)), CSharpSyntaxTree.ParseText(oracle) ],
                [ MetadataReference.CreateFromFile(typeof(object).Assembly.Location) ], new(OutputKind.DynamicallyLinkedLibrary));
            using MemoryStream image = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
            Assert.IsTrue(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            Type type = System.Reflection.Assembly.Load(image.ToArray()).GetType("HeapOracle")!;
            Func<int, uint, int[]> reference = type.GetMethod("Run")!.CreateDelegate<Func<int, uint, int[]>>();
            string caller = PathInOutput("heap.c");
            File.WriteAllText(caller, """
                                      #include <stdio.h>
                                      #include <stdint.h>
                                      #ifdef _WIN32
                                      #include <windows.h>
                                      #define WORKER DWORD WINAPI
                                      #else
                                      #include <pthread.h>
                                      #define WORKER void *
                                      #endif
                                      extern int node_dynamic(int,unsigned), heap_varying(int,int), heap_nested(int,int), heap_sequence(int,int), heap_overlap(int), heap_stream_pair(int), heap_batches(int,int);
                                      extern int heap_exact(int), heap_stream(int), heap_graph(int,unsigned), heap_recursive(int,int), heap_both(int), heap_shared(int), heap_received(int);
                                      extern int node_unique(int,unsigned), node_shared(int,unsigned), node_cycles(int,unsigned), node_repeat(int), node_branch(int,unsigned);
                                      extern int replace_variable(int,unsigned), many_sites(int,unsigned), many_edges(int,unsigned), many_layouts(int,unsigned), many_domains(int,unsigned), frame_root(int,unsigned), replace_owner(int,unsigned), many_loops(int,unsigned), nested_owner(int,unsigned), borrow_region(int,unsigned);
                                      static unsigned sums[4], independent[4];
                                      static WORKER work(void *arg) {
                                          int k = (int)(uintptr_t)arg;
                                          int n = 250000+k;
                                          independent[k] = (unsigned)node_unique(1000000,1)+(unsigned)node_shared(1000000,1847)+(unsigned)node_cycles(1000000,1847)+(unsigned)node_repeat(100000);
                                          independent[k] += (unsigned)many_layouts(250000,1847)+(unsigned)many_domains(250000,1847)+(unsigned)many_loops(250000,0);
                                          sums[k] = (unsigned)heap_exact(n) + (unsigned)heap_stream(n);
                                          return 0;
                                      }
                                      int main(void) {
                                          unsigned seed = 1847;
                                          for (int i=0;i<4096;i++) {
                                              seed = seed * 1664525u + 1013904223u;
                                              int n = (int)((seed >> 8) % 524) - 8;
                                              printf("%d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d %d\n",heap_exact(n),heap_stream(n),heap_graph(n,seed),heap_recursive(n,2),heap_both(n),heap_shared(n),heap_received(n),heap_sequence(n,(int)(seed%3)-1),heap_overlap(n),heap_stream_pair(n),heap_batches(n,(int)(seed&7)),node_unique(n,seed),node_shared(n,seed),node_cycles(n,seed),node_repeat(n),node_branch(n,seed),many_sites(n,seed),many_edges(n,seed),many_layouts(n,seed),many_domains(n,seed),frame_root(n,seed),replace_owner(n,seed),many_loops(n,seed),nested_owner(n,seed),borrow_region(n,seed),replace_variable(n,seed),node_dynamic(n,seed),heap_varying(n,(int)(seed&7)),heap_nested(n,(int)(seed%3)-1));
                                          }
                                      #ifdef _WIN32
                                          HANDLE threads[4];
                                          for (uintptr_t i=0;i<4;i++) if (!(threads[i]=CreateThread(NULL,0,work,(void*)i,0,NULL))) return 1;
                                          if (WaitForMultipleObjects(4,threads,TRUE,INFINITE)!=WAIT_OBJECT_0) return 2;
                                          for (int i=0;i<4;i++) CloseHandle(threads[i]);
                                      #else
                                          pthread_t threads[4];
                                          for (uintptr_t i=0;i<4;i++) if (pthread_create(&threads[i],NULL,work,(void*)i)) return 1;
                                          for (int i=0;i<4;i++) if (pthread_join(threads[i],NULL)) return 2;
                                      #endif
                                          for (unsigned i=1;i<4;i++) if (independent[i] != independent[0]) return 4;
                                          for (unsigned i=0;i<4;i++) if (sums[i] != (250000u+i)*(249999u+i)) return 3;
                                          return 0;
                                      }
                                      """);
            using StringReader rows = new(await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken));
            uint seed = 1847;
            for (int i = 0; i < 4096; i++) {
                seed = unchecked(seed * 1664525u + 1013904223u);
                int n = (int) ((seed >> 8) % 524) - 8;
                Assert.AreEqual(string.Join(" ", reference(n, seed)), rows.ReadLine(), $"{optimization}, i={i}, n={n}");
            }
            Assert.IsNull(rows.ReadLine());
        }
        
        [TestMethod]
        [DataRow("-O0")]
        [DataRow("-O1")]
        [DataRow("-O2")]
        [DataRow("-O3")]
        [DataRow("-Os")]
        [DataRow("-Oz")]
        public async Task NonReplayableInputRetainsEveryValue(string optimization) {
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "input.obj" : "input.o");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("HeapInput.cs"), optimization, "-o", obj ]));
            string caller = PathInOutput("input.c");
            File.WriteAllText(caller, """
                                      #include <stdlib.h>
                                      static int count, consumed, remaining;
                                      extern void reverse_samples(void);
                                      int read_sample(void) {
                                          if (consumed > count) abort();
                                          int index = consumed++;
                                          return index < count ? index ^ 1847 : -1;
                                      }
                                      void write_sample(int value) {
                                          if (consumed != count+1 || remaining == 0 || value != ((--remaining) ^ 1847)) abort();
                                      }
                                      int main(void) {
                                          for (int i=0;i<3;i++) {
                                              count = remaining = i == 0 ? 0 : i == 1 ? 1 : 1000000;
                                              consumed = 0;
                                              reverse_samples();
                                              if (consumed != count+1 || remaining != 0) return 1;
                                          }
                                          return 0;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        [DataRow(true, 8)]
        [DataRow(false, 4)]
        [DataRow(false, 8)]
        public async Task HeapBindingUsesTargetAbi(bool windows, int pointerBytes) {
            string ir = PathInOutput("portable.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Heap.cs"), "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            module.DataLayout = $"e-p:{pointerBytes * 8}:{pointerBytes * 8}";
            // Exercise target binding independently of the test host and linker.
            Type emitter = typeof(Program).Assembly.GetType("Catalyst.CCSC.Backend.ObjectEmitter")!;
            emitter.GetMethod("BindStorage", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, [ module, windows, (uint) pointerBytes ]);
            Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
            string text = module.PrintToString();
            if (windows) {
                Assert.Contains("declare ptr @GetProcessHeap()", text);
                Assert.Contains("declare ptr @HeapAlloc(ptr, i32, i64)", text);
                Assert.Contains("declare i32 @HeapFree(ptr, i32, ptr)", text);
                Assert.DoesNotContain("@malloc", text);
                Assert.Contains("call void @llvm.trap", module.GetNamedFunction("ccsc.heap.release").PrintToString());
            } else {
                Assert.Contains($"declare ptr @malloc(i{pointerBytes * 8})", text);
                Assert.Contains("declare void @free(ptr)", text);
                Assert.DoesNotContain("@HeapAlloc", text);
            }
        }
        
        [TestMethod]
        public async Task ReleaseDeepSharedGraphIteratively() {
            string source = PathInOutput("deep.cs");
            string ir = PathInOutput("deep.ll");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "deep.obj" : "deep.o");
            File.WriteAllText(source, """
                                      class Vertex { public Vertex Left, Right; public int Value; }
                                      public class Tree {
                                          [CCSC.NativeExport("deep")]
                                          public static int Run(int n, int cut) {
                                              Vertex root = null;
                                              while (n-- > 0) {
                                                  root = new Vertex { Left = root, Right = root, Value = n };
                                                  if (n == cut) root = null;
                                              }
                                              if (root == null) return -1;
                                              Vertex child = root.Left;
                                              return child != null && child == root.Right ? child.Value : -2;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "-O0", "--emit-ir", ir, "-o", obj ]));
            string text = File.ReadAllText(ir);
            Assert.Contains("node.pending", text);
            Assert.DoesNotContain("trace.", text);
            string caller = PathInOutput("deep.c");
            File.WriteAllText(caller, """
                                      extern int deep(int,int);
                                      int main(void) {
                                          return deep(1000000,-1)!=1 || deep(1000000,0)!=-1 || deep(2,1)!=-2;
                                      }
                                      """);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task PositiveGuardStillRequiresDynamicStorage() {
            string source = PathInOutput("guarded.cs"), ir = PathInOutput("guarded.ll");
            File.WriteAllText(source, """
                                      class Node { public Node Next; public int Value; }
                                      public class Example {
                                          public static int Build(int n) {
                                              if (n <= 0) return 0;
                                              Node head = null;
                                              for (int i = 0; i < n; i++) head = new Node { Next = head, Value = i };
                                              int sum = 0;
                                              while (head != null) { sum += head.Value; head = head.Next; }
                                              return sum;
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "--ir-only", "-o", ir ]));
            string text = File.ReadAllText(ir);
            Assert.Contains("call ptr @ccsc.heap.acquire", text);
            Assert.DoesNotContain("heap.used", text);
            Assert.DoesNotContain("region.objects", text);
        }
        
        [TestMethod]
        public async Task DynamicFactoriesForwardAndDiscardRepeatedResults() {
            string source = PathInOutput("forward.cs");
            string ir = PathInOutput("forward.ll");
            File.WriteAllText(source, """
                                      class C {
                                          C next;
                                          static C Build(int n) {
                                              C h = null;
                                              while (n-- > 0) h = new C { next = h };
                                              return h;
                                          }
                                          static C Forward(int n) => Build(n);
                                          [CCSC.NativeExport("discard")]
                                          static void Discard(int n) {
                                              while (n-- > 0) Forward(n);
                                          }
                                      }
                                      """);
            Assert.AreEqual(0, await Program.Main([ source, "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            string discard = module.GetNamedFunction("discard").PrintToString();
            Assert.Contains("loop.release", discard);
            Assert.Contains("@ccsc.heap.release", discard);
            Assert.DoesNotContain("node.", discard);
        }
        
        [TestMethod]
        [DataRow(1, "i8")]
        [DataRow(253, "i8")]
        [DataRow(254, "i16")]
        public async Task IndependentCounterIncludesTransientOwner(int aliases, string width) {
            string source = PathInOutput("counts.cs");
            string ir = PathInOutput("counts.ll");
            System.Text.StringBuilder bindings = new(), retain = new(), observe = new();
            for (int i = 0; i < aliases; i++) {
                bindings.Append($"Node a{i}=null;");
                retain.Append($"if(n=={i}) a{i}=head;");
                observe.Append($"if(a{i}!=null) sum+=a{i}.Value;");
            }
            File.WriteAllText(source, $$"""
                                        class Node { public Node Next; public int Value; }
                                        public class Demo {
                                            public static int Run(int n) {
                                                Node head=null;
                                                int sum=0;
                                                {{bindings}}
                                                while(n-->0) {
                                                    head=new Node { Next=head, Value=n };
                                                    {{retain}}
                                                    if(head!=null && (n&1)==0) head=head.Next;
                                                }
                                                {{observe}}
                                                return sum;
                                            }
                                        }
                                        """);
            Assert.AreEqual(0, await Program.Main([ source, "--ir-only", "-o", ir ]));
            string text = File.ReadAllText(ir);
            Assert.Contains("node.overflow", text);
            Assert.Contains("sub " + width + " ", text);
            Assert.DoesNotContain("trace.", text);
            Assert.DoesNotContain("reuse.", text);
        }
        
        [TestMethod]
        public async Task StorageSupportFollowsReachability() {
            string ir = PathInOutput("minimal.ll");
            string source = PathInOutput("unreachable.cs");
            File.WriteAllText(source, """
                                      class Node { public Node Next; }
                                      public class Demo {
                                          public static int Double(int n) => n+n;
                                          private static int Unused(int n) {
                                              Node head = null;
                                              while (n-- > 0) head = new Node { Next = head };
                                              return head == null ? 0 : 1;
                                          }
                                      }
                                      """);
            foreach (string input in new[] {
                source, ProgramFile("PrimitiveControlFlow.cs"), ProgramFile("Objects.cs"), ProgramFile("Graphs.cs"), ProgramFile("Reachability.cs"), ProgramFile("OwnershipBench.cs")
            }) {
                Assert.AreEqual(0, await Program.Main([ input, "--ir-only", "-o", ir ]));
                string text = File.ReadAllText(ir);
                foreach (string absent in new[] {
                    "ccsc.heap.", "heap.head", "heap.limit", "heap.used", "heap.allocation", "global_ctors", "global_dtors", "@malloc", "@free", "@HeapAlloc"
                }) {
                    Assert.DoesNotContain(absent, text, input);
                }
            }
        }
        
        [TestMethod]
        public async Task ObservedGraphAndComputedExtent() {
            string ir = PathInOutput("reachable.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Reachability.cs"), "--ir-only", "-o", ir ]));
            using LLVMContextRef context = LLVMContextRef.Create();
            using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
            string graph = module.GetNamedFunction("topology").PrintToString();
            Assert.AreEqual(2, graph.Split("alloca [4 x { i32, ptr }]").Length - 1);
            Assert.AreEqual(2, graph.Split("alloca [3 x { ptr }]").Length - 1);
            Assert.Contains("region.root", graph);
            Assert.DoesNotContain("region.counts", graph);
            Assert.DoesNotContain("atomic", graph);
            string single = module.GetNamedFunction("single_root").PrintToString();
            Assert.AreEqual(3, single.Split("alloca [2 x").Length - 1);
            Assert.DoesNotContain("region.search", single);
            string computed = module.GetNamedFunction("computed").PrintToString();
            Assert.Contains("region.objects = alloca { i32, ptr }, i32 %", computed);
            Assert.AreEqual(1, computed.Split("call i32").Length - 1);
            Assert.AreEqual(2, File.ReadAllText(ir).Split("region.objects = alloca { i32, ptr }, i32 %").Length - 1);
        }
        
        [TestMethod]
        public async Task StabilizedStorageLayouts() {
            string ir = PathInOutput("stable.ll");
            Assert.AreEqual(0, await Program.Main([ ProgramFile("Stability.cs"), "--ir-only", "-o", ir ]));
            foreach (int bits in new[] {
                32, 64
            }) {
                using LLVMContextRef context = LLVMContextRef.Create();
                using LLVMModuleRef module = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
                module.DataLayout = $"e-p:{bits}:{bits}-i64:{bits}";
                Assert.IsTrue(module.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
                string Function(string name) {
                    return module.GetNamedFunction(name).PrintToString();
                }
                Assert.DoesNotContain("getelementptr", Function("projection"));
                Assert.Contains("select i1", Function("projection"));
                Assert.DoesNotContain("object.", Function("unobserved"));
                Assert.DoesNotContain("region.", Function("copies"));
                Assert.Contains("region.objects = alloca { i32, ptr }, i32 %", Function("runtime_length"));
                Assert.Contains("region.objects = alloca [18 x", Function("ranges"));
                Assert.Contains("region.objects = alloca [3 x", Function("window"));
                Assert.Contains("region.objects = alloca [8 x", Function("reset_chain"));
                Assert.Contains("region.counts", Function("overlap"));
                LLVMTypeRef packed = module.GetNamedFunction("packing").EntryBasicBlock.FirstInstruction.AllocatedType;
                Assert.AreEqual(8UL, module.DataLayoutObject.OffsetOfElement(packed, 1));
                Assert.AreEqual(bits == 32 ? 12UL : 16UL, module.DataLayoutObject.ABISizeOfType(packed));
                Assert.Contains("region.root", Function("changing"));
                Assert.Contains("region.objects = alloca [4 x", Function("changing"));
                Assert.DoesNotContain("region.cursor", Function("changing"));
                Assert.DoesNotContain("region.counts", Function("changing"));
                Assert.DoesNotContain("region.root", Function("projection"));
                Assert.Contains("shl i64", Function("observe"));
                Assert.DoesNotContain("region.counts", Function("observe"));
                Assert.Contains("@ccsc.static.Root", module.GetNamedGlobal("ccsc.static.Linked").PrintToString());
                Assert.AreEqual(IntPtr.Zero, module.GetNamedGlobal("ccsc.static.Alias").Handle);
                LLVMTypeRef array = module.GetNamedFunction("window").EntryBasicBlock.FirstInstruction.AllocatedType;
                Assert.AreEqual(6UL * (ulong) (bits / 8), module.DataLayoutObject.ABISizeOfType(array));
            }
        }
        
        [TestMethod]
        [DataRow(63)]
        [DataRow(64)]
        public async Task OccupancyMaskBoundary(int owners) {
            string source = PathInOutput("slots.cs"), ir = PathInOutput("slots.ll");
            string obj = PathInOutput(OperatingSystem.IsWindows() ? "slots.obj" : "slots.o");
            System.Text.StringBuilder code = new("class N { public N Next; public int Id; } class Slots { static void Set(N to, N from) { to.Next=from; } [CCSC.NativeExport(\"check_slots\")] static int Run(int n) {");
            for (int i = 0; i < owners; i++) {
                code.Append($"N a{i}=new N();");
            }
            code.Append("for (int i=0;i<n;i++) { N x=new N { Id=i };");
            for (int i = 0; i < owners; i++) {
                code.Append($"if (i%{owners}=={i}) Set(a{i},x);");
            }
            code.Append("} int sum=0;");
            for (int i = 0; i < owners; i++) {
                code.Append($"N p{i}=a{i}.Next; if (p{i}!=null) sum+=p{i}.Id;");
            }
            File.WriteAllText(source, code.Append("return sum; } }").ToString());
            Assert.AreEqual(0, await Program.Main([ source, "-O2", "--emit-ir", ir, "-o", obj ]));
            string text = File.ReadAllText(ir);
            Assert.Contains($"region.objects = alloca [{owners + 1} x", text);
            Assert.AreEqual(owners == 63, text.Contains("shl i64", StringComparison.Ordinal));
            string caller = PathInOutput("slots.c");
            File.WriteAllText(caller, $"extern int check_slots(int); int main(void) {{return check_slots(4096)!={owners * (8191 - owners) / 2};}}");
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task WindowsEntryTermination() {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64) {
                Assert.Inconclusive("Requires a Windows x64 loader and linker.");
            }
            string source = PathInOutput("Entry.cs");
            foreach (bool explicitExit in new[] {
                true, false
            }) {
                string exe = PathInOutput(explicitExit ? "exit.exe" : "return.exe");
                string import = explicitExit ? "[CCSC.NativeImport(\"ExitProcess\")] static extern void Exit(uint code);" : "";
                string body = explicitExit ? "Exit(37u);" : "";
                File.WriteAllText(source, $"class Entry {{ {import} [CCSC.NativeExport(\"start\")] static void Start() {{ {body} }} }}");
                string[] libraries = explicitExit ? [ "--lib", "kernel32.lib" ] : [ ];
                Assert.AreEqual(0, await Program.Main([ source, "--exe", "--entry", "start", .. libraries, "-Oz", "-o", exe ]));
                using System.Diagnostics.Process child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) {
                    UseShellExecute = false
                })!;
                using System.Threading.CancellationTokenSource timeout = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try {
                    await child.WaitForExitAsync(timeout.Token);
                } catch (OperationCanceledException) when (!child.HasExited) {
                    try {
                        Assert.Fail($"{exe} still running with {child.Threads.Count} threads after cancellation.");
                    } finally {
                        child.Kill(true);
                        await child.WaitForExitAsync();
                    }
                }
                // A void return has no specified process status.
                if (explicitExit) {
                    Assert.AreEqual(37, child.ExitCode);
                }
            }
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
            foreach (int bits in new[] {
                32, 64
            }) {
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
