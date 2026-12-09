using System;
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
        
        public TestContext TestContext { get; set; }
        
    }
    
}
