using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Catalyst.CCSC.Tests {
    
    internal static class NativeCaller {
        
        internal static async Task<string> LinkAndRun(string directory, string? caller, string obj, CancellationToken token) {
            string exe = Path.Combine(directory, OperatingSystem.IsWindows() ? "caller.exe" : "caller");
            string? configuredCompiler = Environment.GetEnvironmentVariable("CC");
            string cc = configuredCompiler ?? (OperatingSystem.IsWindows() ? "cl" : "cc");
            bool msvc = Path.GetFileNameWithoutExtension(cc).ToLowerInvariant() is "cl" or "clang-cl";
            string[] inputs = caller == null ? [ obj ] : [ caller, obj ];
            // Standalone COFF objects have no MSVC default CRT linker directive.
            string[] crt = caller == null ? [ "/link", "libcmt.lib" ] : [ ];
            ProcessStartInfo compile = Command(cc, msvc ? [ "/nologo", .. inputs, "/Fe" + exe, .. crt ] : [ .. inputs, "-o", exe, "-lm" ]);
            try {
                await Run(compile);
            } catch (Win32Exception error) when (error.NativeErrorCode == 2 && OperatingSystem.IsWindows() && configuredCompiler == null) {
                await CompileWithVisualStudio();
            }
            ProcessStartInfo execute = Command(exe);
            execute.RedirectStandardOutput = true;
            return await Run(execute);
            
            async Task CompileWithVisualStudio() {
                string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Microsoft Visual Studio", "Installer", "vswhere.exe");
                string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
                string component = arch == "arm64" ? "ARM64" : "x86.x64";
                const string missing = "Install Visual Studio C++ Build Tools with the Windows SDK, or set CC to a configured C compiler.";
                Assert.IsTrue(File.Exists(vswhere), missing);
                ProcessStartInfo locate = Command(vswhere, "-latest", "-products", "*", "-requires",
                    "Microsoft.VisualStudio.Component.VC.Tools." + component, "-property", "installationPath", "-utf8");
                locate.RedirectStandardOutput = true;
                locate.StandardOutputEncoding = System.Text.Encoding.UTF8;
                string install = (await Run(locate)).Trim();
                Assert.IsFalse(string.IsNullOrEmpty(install), missing);
                ProcessStartInfo shell = Command(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
                shell.Environment["CCSC_DEV_CMD"] = Path.Combine(install, "Common7", "Tools", "VsDevCmd.bat");
                shell.Environment["CCSC_CALLER"] = caller;
                shell.Environment["CCSC_OBJECT"] = obj;
                shell.Environment["CCSC_EXE"] = exe;
                string source = caller == null ? "" : "\"%CCSC_CALLER%\" ";
                shell.Arguments = $"/d /v:off /s /c \"\"%CCSC_DEV_CMD%\" -no_logo -arch={arch} && cl /nologo {source}\"%CCSC_OBJECT%\" /Fe\"%CCSC_EXE%\" {string.Join(' ', crt)}\"";
                await Run(shell);
            }
            
            ProcessStartInfo Command(string program, params string[] args) {
                ProcessStartInfo start = new(program) {
                    WorkingDirectory = directory, UseShellExecute = false
                };
                foreach (string arg in args) {
                    start.ArgumentList.Add(arg);
                }
                return start;
            }
            
            async Task<string> Run(ProcessStartInfo start) {
                using Process process = Process.Start(start)!;
                Task<string>? output = start.RedirectStandardOutput ? process.StandardOutput.ReadToEndAsync() : null;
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
                Assert.AreEqual(0, process.ExitCode, start.FileName);
                return output == null ? "" : await output;
            }
        }
        
    }
    
}
