using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    internal static class NativeCaller {
        
        internal static async Task LinkAndRun(string directory, string caller, string obj, CancellationToken token) {
            string exe = Path.Combine(directory, OperatingSystem.IsWindows() ? "caller.exe" : "caller");
            string cc = Environment.GetEnvironmentVariable("CC") ?? (OperatingSystem.IsWindows() ? "cl" : "cc");
            bool msvc = Path.GetFileNameWithoutExtension(cc).ToLowerInvariant() is "cl" or "clang-cl";
            await Run(cc, msvc ? [ "/nologo", caller, obj, "/Fe" + exe ] : [ caller, obj, "-o", exe, "-lm" ]);
            await Run(exe, [ ]);
            
            async Task Run(string program, string[] args) {
                ProcessStartInfo start = new(program) {
                    WorkingDirectory = directory, UseShellExecute = false
                };
                foreach (string arg in args) {
                    start.ArgumentList.Add(arg);
                }
                using Process process = Process.Start(start)!;
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(60));
                try {
                    await process.WaitForExitAsync(timeout.Token);
                } catch (OperationCanceledException) {
                    if (!process.HasExited) {
                        process.Kill(true);
                    }
                    throw;
                }
                Assert.AreEqual(0, process.ExitCode, program);
            }
        }
        
    }
    
}
