using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using LLVMSharp.Interop;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    [TestClass]
    public sealed class ProcedureTests {
        
        public TestContext TestContext { get; set; } = null!;
        private DirectoryInfo output = null!;
        
        private static string Example(string name) {
            return Path.Combine(AppContext.BaseDirectory, "Programs", name);
        }
        
        private string FileInOutput(string name) {
            return Path.Combine(output.FullName, name);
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
        public async Task CrossFileCallsLinkWithC() {
            string obj = FileInOutput(OperatingSystem.IsWindows() ? "procedures.obj" : "procedures.o");
            Assert.AreEqual(0, await Program.Main([ Example("Procedures.cs"), Example("Numbers.cs"), "-o", obj ]));
            string caller = FileInOutput("caller.c");
            await File.WriteAllTextAsync(caller, """
                                                 #include <stdint.h>
                                                 extern int64_t exercise(int32_t);
                                                 extern int8_t adjust_twice(int8_t);
                                                 static int trace;
                                                 void record_value(int32_t value) { trace = trace * 100 + value; }
                                                 int8_t adjust_small(int8_t value, uint8_t amount) { return (int8_t)(value + amount); }
                                                 int main(void) {
                                                     if (exercise(6) != 749 || trace != 2101) return 1;
                                                     trace = 0;
                                                     if (exercise(3) != 35 || trace != 21) return 2;
                                                     if (adjust_twice(-120) != -115) return 3;
                                                     return 0;
                                                 }
                                                 """, TestContext.CancellationToken);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
        [TestMethod]
        public async Task PortableIrRoundTripsAndNamesSurviveInputReordering() {
            string a = Example("Procedures.cs"), b = Example("Numbers.cs");
            string ir = FileInOutput("module.ll");
            string[]? first = null;
            foreach (string[] inputs in new[] {
                new[] {
                    a, b
                },
                new[] {
                    b, a
                }
            }) {
                Assert.AreEqual(0, await Program.Main([ .. inputs, "--ir-only", "-o", ir ]));
                string text = await File.ReadAllTextAsync(ir, TestContext.CancellationToken);
                Assert.Contains("declare signext i8 @adjust_small(i8 signext, i8 zeroext)", text);
                Assert.Contains("call signext i8 @adjust_small(i8 signext", text);
                Assert.DoesNotContain("target triple", text);
                Assert.DoesNotContain("target datalayout", text);
                string[] definitions = text.Split('\n').Where(l => l.StartsWith("define ", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
                Assert.AreEqual(2, definitions.Count(l => l.Contains("Numbers.Pick$", StringComparison.Ordinal)));
                if (first != null) {
                    CollectionAssert.AreEqual(first, definitions);
                }
                first = definitions;
                using LLVMContextRef context = LLVMContextRef.Create();
                // ParseIR takes ownership of the memory buffer.
                using LLVMModuleRef parsed = context.ParseIR(LLVMMemoryBufferRef.CreateWithContentsOfFile(ir));
                Assert.IsTrue(parsed.TryVerify(LLVMVerifierFailureAction.LLVMReturnStatusAction, out string error), error);
            }
        }
        
        [TestMethod]
        public async Task PartialClassesAndFileLocalTypesUseRoslynIdentity() {
            string a = FileInOutput("A.cs"), b = FileInOutput("B.cs"), ir = FileInOutput("partial.ll");
            File.WriteAllText(a, """
                                 file class Local { public static int Value() => 11; }
                                 partial class Pair { private static int First() => Local.Value(); }
                                 """);
            File.WriteAllText(b, """
                                 file class Local { public static int Value() => 22; }
                                 partial class Pair { public static int Sum() => First() + Local.Value(); }
                                 """);
            Assert.AreEqual(0, await Program.Main([ a, b, "--ir-only", "-o", ir ]));
            string[] calls = File.ReadAllLines(ir).Where(l => l.Contains("call i32", StringComparison.Ordinal)
                                                              && l.Contains("Value$", StringComparison.Ordinal)).Distinct().ToArray();
            Assert.AreEqual(2, calls.Select(l => l[l.IndexOf('@')..]).Distinct().Count());
        }
        
        [TestMethod]
        public async Task OutputsCannotOverwriteSecondarySources() {
            string a = FileInOutput("A.cs"), b = FileInOutput("B.cs");
            const string original = "class B { internal static int F() => 123; }";
            File.WriteAllText(a, "class A { static int G() => B.F(); }");
            File.WriteAllText(b, original);
            Assert.AreNotEqual(0, await Program.Main([ a, b, "--ir-only", "-o", b ]));
            Assert.AreEqual(original, File.ReadAllText(b));
        }
        
        [TestMethod]
        [DataRow("private static int Hidden() => 1;", "A.Hidden()", "CS0122")]
        [DataRow("public static int F(int i) => i;", "A.F()", "CS7036")]
        [DataRow("public static int F(short n, int m) => n; public static int F(int n, short m) => m;", "A.F(1, 1)", "CS0121")]
        [DataRow("public static int F() => 0;", "System.Math.Abs(-1)", "CCSC1001")]
        [DataRow("public static extern int F();", "A.F()", "CCSC1001")]
        [DataRow("[CCSC.NativeImport(\"bad\")] public static int F() => 1;", "A.F()", "CCSC1001")]
        [DataRow("[CCSC.NativeExport(\"not.valid\")] public static int F() => 1;", "A.F()", "CCSC1001")]
        [DataRow("[CCSC.NativeImport(\"same\")] public static extern int F(); [CCSC.NativeExport(\"same\")] static int G() => 2;", "A.F()", "Duplicate native symbol")]
        [DoNotParallelize]
        public async Task RejectedCallsAndDeclarationsPreserveOutput(string member, string expression, string diagnostic) {
            string a = FileInOutput("A.cs"), b = FileInOutput("B.cs"), ir = FileInOutput("old.ll");
            File.WriteAllText(a, $"class A {{ {member} }}");
            File.WriteAllText(b, $"class B {{ static int Run() => {expression}; }}");
            File.WriteAllText(ir, "old");
            using StringWriter errors = new();
            TextWriter previous = Console.Error;
            try {
                Console.SetError(errors);
                Assert.AreNotEqual(0, await Program.Main([ a, b, "--ir-only", "-o", ir ]));
            } finally {
                Console.SetError(previous);
            }
            Assert.Contains(diagnostic, errors.ToString());
            Assert.AreEqual("old", File.ReadAllText(ir));
        }
        
    }
    
}
