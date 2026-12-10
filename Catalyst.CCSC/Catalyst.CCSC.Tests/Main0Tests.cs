using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    [TestClass]
    public sealed class Main0Tests {
        
        [TestMethod]
        public async Task MainCompilesToReturnZero() {
            string source = Path.Combine(AppContext.BaseDirectory, "Programs", "Main0.cs");
            DirectoryInfo output = Directory.CreateTempSubdirectory();
            try {
                string ir = Path.Combine(output.FullName, "Main0.ll");
                string obj = Path.ChangeExtension(ir, OperatingSystem.IsWindows() ? ".obj" : ".o");
                int exitCode = await Program.Main([ source, "-o", obj, "--emit-ir", ir ]);
                Assert.AreEqual(0, exitCode);
                Assert.IsGreaterThan(0, new FileInfo(obj).Length);
                string module = await File.ReadAllTextAsync(ir, TestContext.CancellationToken);
                Assert.Contains("define i32 @Main()", module);
                Assert.Contains("ret i32 0", module);
            } finally {
                output.Delete(true);
            }
        }
        
        [TestMethod]
        public async Task X64ObjectHasExpectedMachineType() {
            string source = Path.Combine(AppContext.BaseDirectory, "Programs", "Main0.cs");
            DirectoryInfo output = Directory.CreateTempSubdirectory();
            try {
                string obj = Path.Combine(output.FullName, "main.o");
                Assert.AreEqual(0, await Program.Main([ source, "--arch", "x64", "-o", obj ]));
                byte[] data = await File.ReadAllBytesAsync(obj, TestContext.CancellationToken);
                if (OperatingSystem.IsWindows()) {
                    Assert.AreEqual((ushort) 0x8664, BinaryPrimitives.ReadUInt16LittleEndian(data)); // COFF AMD64
                } else if (OperatingSystem.IsMacOS()) {
                    Assert.AreEqual(0xfeedfacfu, BinaryPrimitives.ReadUInt32LittleEndian(data)); // Mach-O 64
                    Assert.AreEqual(0x01000007u, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4))); // CPU_TYPE_X86_64
                } else {
                    Assert.AreEqual((byte) 2, data[4]); // ELFCLASS64
                    Assert.AreEqual((ushort) 62, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(18))); // EM_X86_64
                }
            } finally {
                output.Delete(true);
            }
        }
        
        public TestContext TestContext { get; set; }
        
    }
    
}
