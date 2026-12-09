using System;
using System.IO;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    [TestClass]
    public sealed class PrimitiveControlFlowTests {
        
        public TestContext TestContext { get; set; } = null!;
        private DirectoryInfo output = null!;
        private string Source => Path.Combine(AppContext.BaseDirectory, "Programs", "PrimitiveControlFlow.cs");
        
        [TestInitialize]
        public void Prepare() {
            output = Directory.CreateTempSubdirectory();
        }
        
        [TestCleanup]
        public void CleanUp() {
            output.Delete(true);
        }
        
        [TestMethod]
        public async Task PortableIrMatchesObjectSidecarAndAllocatesInEntry() {
            string portable = Path.Combine(output.FullName, "portable.ll");
            string sidecar = Path.Combine(output.FullName, "object.ll");
            string obj = Path.Combine(output.FullName, "program.o");
            Assert.AreEqual(0, await Program.Main([ Source, "--ir-only", "-o", portable ]));
            Assert.AreEqual(0, await Program.Main([ Source, "--emit-ir", sidecar, "-o", obj ]));
            string ir = await File.ReadAllTextAsync(portable, TestContext.CancellationToken);
            Assert.AreEqual(ir, await File.ReadAllTextAsync(sidecar, TestContext.CancellationToken));
            Assert.DoesNotContain("target triple", ir);
            Assert.DoesNotContain("target datalayout", ir);
            Assert.Contains("phi i1", ir);
            bool entry = false;
            foreach (string line in ir.Split('\n')) {
                if (line.Length > 0 && char.IsLetter(line[0]) && line.Contains(':')) {
                    entry = line.StartsWith("entry:", StringComparison.Ordinal);
                }
                if (line.Contains(" alloca ")) {
                    Assert.IsTrue(entry, line);
                }
            }
        }
        
        [TestMethod]
        [DataRow("if (x) return 1; return 0;", "CS0029")]
        [DataRow("return (x && true);", "CS0019")]
        [DataRow("return true < false;", "CS0019")]
        [DataRow("x <<= 2.5; return x;", "CS0019")]
        [DataRow("x &= false; return x;", "CS0019")]
        [DataRow("const int c = 0; c++; return c;", "CS1059")]
        [DataRow("break; return x;", "CS0139")]
        [DataRow("continue; return x;", "CS0139")]
        [DataRow("for (int i = 0; i < x; i++) {} return i;", "CS0103")]
        [DataRow("while (false) {} return checked(++x);", "CCSC1001")]
        [DataRow("checked { x *= 2; } return x;", "CCSC1001")]
        [DoNotParallelize]
        public async Task RejectsInvalidOperations(string body, string code) {
            string input = Path.Combine(output.FullName, "Invalid.cs");
            await File.WriteAllTextAsync(input, $"class Invalid {{ static int F(int x) {{ {body} }} }}", TestContext.CancellationToken);
            TextWriter previous = Console.Error;
            using StringWriter errors = new();
            try {
                Console.SetError(errors);
                Assert.AreNotEqual(0, await Program.Main([ input, "--ir-only" ]));
            } finally {
                Console.SetError(previous);
            }
            Assert.Contains(code, errors.ToString());
            Assert.IsFalse(File.Exists(Path.ChangeExtension(input, ".ll")));
        }
        
        [TestMethod]
        public async Task NativeOperatorsAndLoops() {
            string obj = Path.Combine(output.FullName, OperatingSystem.IsWindows() ? "program.obj" : "program.o");
            Assert.AreEqual(0, await Program.Main([ Source, "-o", obj ]));
            string caller = Path.Combine(output.FullName, "caller.c");
            await File.WriteAllTextAsync(caller, """
                                                 #include <stdint.h>
                                                 #include <stdbool.h>
                                                 #include <math.h>
                                                 extern int Compare(double, double);
                                                 extern bool Ordered(int64_t, uint32_t, uint64_t);
                                                 extern int Logic(bool, bool);
                                                 extern bool Toggle(bool, bool);
                                                 extern int Small(int8_t, uint16_t);
                                                 extern bool Guard(int);
                                                 extern int64_t Shift(int64_t, int);
                                                 extern bool ShiftSigns(int, int);
                                                 extern uint32_t Bits(uint32_t, int);
                                                 extern int Update(uint8_t, int16_t, int);
                                                 extern double Floating(double);
                                                 extern int Loops(int);
                                                 extern int Count(int);
                                                 int main(void) {
                                                     if (Compare(NAN, 0) != 2 || Compare(0, NAN) != 2 || Compare(-0.0, 0) != 41) return 1;
                                                     if (Compare(-1, 2) != 14 || Compare(2, -1) != 50) return 2;
                                                     if (!Ordered(-1, UINT32_MAX, UINT64_MAX) || Ordered(0, 2, 1)) return 3;
                                                     if (Logic(false, false) != 5 || Logic(false, true) != 1) return 4;
                                                     if (Logic(true, false) != 2 || Logic(true, true) != 1) return 5;
                                                     if (!Guard(0) || !Guard(5) || Guard(3) || Guard(20)) return 6;
                                                     if (Shift(-2, -1) != INT64_C(-2) || Shift(3, 64) != 3) return 7;
                                                     if (Bits(1, 32) != UINT32_C(0xfffffff8) || Bits(4, -32) != UINT32_C(0xfffffff9)) return 8;
                                                     if (Update(255, -32768, 9) != 65793) return 9;
                                                     if (Floating(6.25) != 13.75 || Floating(-6.25) != -13.75) return 10;
                                                     if (Loops(0) != 0 || Loops(3) != 10 || Loops(100) != 25) return 11;
                                                     if (Count(-2) != -2 || Count(1000000) != 0) return 12;
                                                     if (!Toggle(true, false) || Toggle(false, true)) return 13;
                                                     if (Small(-128, 65535) != -128) return 14;
                                                     if (!ShiftSigns(-4, 33) || ShiftSigns(-4, 32)) return 15;
                                                     return 0;
                                                 }
                                                 """, TestContext.CancellationToken);
            await NativeCaller.LinkAndRun(output.FullName, caller, obj, TestContext.CancellationToken);
        }
        
    }
    
}
