using System;
using System.IO;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    [TestClass]
    public sealed class LocalAssignmentsTests {
        
        public TestContext TestContext { get; set; } = null!;
        private DirectoryInfo output = null!;
        private string Source => Path.Combine(output.FullName, "LocalAssignments.cs");
        
        [TestInitialize]
        public void Prepare() {
            output = Directory.CreateTempSubdirectory();
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Programs", "LocalAssignments.cs"), Source);
        }
        
        [TestCleanup]
        public void CleanUp() {
            output.Delete(true);
        }
        
        [TestMethod]
        public async Task IrOnlyWritesPortableModule() {
            Assert.AreEqual(0, await Program.Main([ Source, "--ir-only" ]));
            string ir = await File.ReadAllTextAsync(Path.ChangeExtension(Source, ".ll"), TestContext.CancellationToken);
            Assert.Contains("@Calculate(", ir);
            Assert.Contains("ret i64", ir);
            Assert.DoesNotContain("target triple", ir);
            Assert.DoesNotContain("target datalayout", ir);
            Assert.IsFalse(File.Exists(Path.ChangeExtension(Source, ".obj")));
            Assert.IsFalse(File.Exists(Path.ChangeExtension(Source, ".o")));
        }
        
        [TestMethod]
        [DataRow("string s = null; return p;", "CCSC1001")]
        [DataRow("int x; return x;", "CS0165")]
        [DataRow("{ int x = 1; } return x;", "CS0103")]
        [DataRow("byte x = p; return x;", "CS0266")]
        [DataRow("int x = p; return checked(x + 1);", "CCSC1001")]
        [DataRow("int x = p; ref int alias = ref x; return alias;", "CCSC1001")]
        [DataRow("return p; switch (p) { default: return 1; }", "CCSC1001")]
        [DoNotParallelize]
        public async Task InvalidBodyPreservesExistingOutput(string body, string expectedDiagnostic) {
            await File.WriteAllTextAsync(Source, $"class Test {{ static int F(int p) {{ {body} }} }}", TestContext.CancellationToken);
            string path = Path.Combine(output.FullName, "existing.ll");
            await File.WriteAllTextAsync(path, "previous output", TestContext.CancellationToken);
            TextWriter previous = Console.Error;
            using StringWriter diagnostics = new();
            try {
                Console.SetError(diagnostics);
                Assert.AreNotEqual(0, await Program.Main([ Source, "--ir-only", "-o", path ]));
            } finally {
                Console.SetError(previous);
            }
            Assert.Contains(expectedDiagnostic, diagnostics.ToString());
            Assert.AreEqual("previous output", await File.ReadAllTextAsync(path, TestContext.CancellationToken));
        }
        
        [TestMethod]
        public async Task NativeCallerObservesScopeAndNumericSemantics() {
            string obj = Path.ChangeExtension(Source, OperatingSystem.IsWindows() ? ".obj" : ".o");
            Assert.AreEqual(0, await Program.Main([ Source, "-o", obj ]));
            string caller = Path.Combine(output.FullName, "caller.c");
            await File.WriteAllTextAsync(caller, """
                                                 #include <stdint.h>
                                                 extern int64_t Calculate(uint8_t, int32_t);
                                                 extern int32_t AssignmentOrder(int32_t);
                                                 extern int32_t Narrow(int32_t);
                                                 extern uint32_t Remainder(uint32_t, uint32_t);
                                                 extern double Average(float, double);
                                                 extern void Finish(int32_t);
                                                 int main(void) {
                                                     Finish(INT32_MAX);
                                                     if (Calculate(200, -300) != -199) return 1;
                                                     if (AssignmentOrder(4) != 12 || AssignmentOrder(INT32_MAX) != 2) return 2;
                                                     if (Narrow(65535) != -1 || Narrow(65536) != 0) return 3;
                                                     if (Remainder(UINT32_MAX, 7) != 3) return 4;
                                                     if (Average(3.5f, 5.0) != 4.25) return 5;
                                                     return 0;
                                                 }
                                                 """, TestContext.CancellationToken);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
    }
    
}
