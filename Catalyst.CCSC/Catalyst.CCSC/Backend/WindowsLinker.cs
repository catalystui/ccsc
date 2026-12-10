using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Catalyst.CCSC.Frontend;

using LLVMSharp.Interop;

namespace Catalyst.CCSC.Backend {
    
    internal static class WindowsLinker {
        
        internal static void Emit(LLVMModuleRef module, string output, string entry, string[] libraries, string optimization, CancellationToken token) {
            // Resolve user paths before moving into the private link directory. Bare library names use LIB.
            string[] libs = Array.ConvertAll(libraries, lib => {
                if (!lib.EndsWith(".lib", StringComparison.OrdinalIgnoreCase) || lib.IndexOfAny([ '"', '\r', '\n' ]) >= 0 ||
                    lib[0] is '@' or '-' || lib.StartsWith('/') && !Path.IsPathFullyQualified(lib)) {
                    throw new CompilationError($"error CCSC0002: Expected an import library name or path, got '{lib}'.");
                }
                return lib == Path.GetFileName(lib) && !File.Exists(lib) ? lib : Path.GetFullPath(lib);
            });
            DirectoryInfo work = Directory.CreateTempSubdirectory("ccsc-link-");
            try {
                ObjectEmitter.Emit(module, Path.Combine(work.FullName, "program.obj"), true, optimization, entry);
                string[] flags = [
                    "/NOLOGO", "/WX", "/MACHINE:X64", "/SUBSYSTEM:CONSOLE", "/NODEFAULTLIB", "/ENTRY:" + entry,
                    "/INCREMENTAL:NO", "/DEBUG:NONE", "/MANIFEST:NO", "/DYNAMICBASE", "/HIGHENTROPYVA", "/NXCOMPAT",
                    "/FIXED:NO", "/FILEALIGN:512", "/OPT:REF,ICF", "/OUT:program.exe", "program.obj",
                    .. optimization is "Os" or "Oz" ?
                        new[] {
                            "/MERGE:.pdata=.rdata"
                        } :
                        Array.Empty<string>(),
                    .. libs
                ];
                File.WriteAllLines(Path.Combine(work.FullName, "link.rsp"), flags.Select(a => "\"" + a + "\""), Encoding.Unicode);
                string? vc = Environment.GetEnvironmentVariable("VCToolsInstallDir");
                string? host = Environment.GetEnvironmentVariable("VSCMD_ARG_HOST_ARCH");
                string linker = Path.Combine(vc ?? "", "bin", "Host" + host, "x64", "link.exe");
                if (vc != null && Environment.GetEnvironmentVariable("VSCMD_ARG_TGT_ARCH") == "x64" && File.Exists(linker)) {
                    Run(new(linker) {
                        ArgumentList = {
                            "@link.rsp"
                        }
                    });
                } else {
                    string vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                        "Microsoft Visual Studio", "Installer", "vswhere.exe");
                    if (!File.Exists(vswhere)) {
                        throw MissingToolchain();
                    }
                    string vs = Run(new(vswhere) {
                        ArgumentList = {
                            "-latest",
                            "-products",
                            "*",
                            "-requires",
                            "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                            "-property",
                            "installationPath",
                            "-utf8"
                        },
                        StandardOutputEncoding = Encoding.UTF8
                    }).Trim();
                    if (vs.Length == 0) {
                        throw MissingToolchain();
                    }
                    // Only the trusted developer script is evaluated by cmd. User arguments live in the response file.
                    ProcessStartInfo shell = new(Path.Combine(Environment.SystemDirectory, "cmd.exe")) {
                        Arguments = "/d /v:off /s /c \"\"%CCSC_VSDEVCMD%\" -no_logo -arch=x64 && link.exe @link.rsp\""
                    };
                    shell.Environment["CCSC_VSDEVCMD"] = Path.Combine(vs, "Common7", "Tools", "VsDevCmd.bat");
                    Run(shell);
                }
                File.Move(Path.Combine(work.FullName, "program.exe"), output);
            } finally {
                work.Delete(true);
            }
            
            string Run(ProcessStartInfo info) {
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.WorkingDirectory = work.FullName;
                info.RedirectStandardOutput = info.RedirectStandardError = true;
                info.Environment.Remove("LINK");
                info.Environment.Remove("_LINK_");
                try {
                    using Process process = Process.Start(info)!;
                    Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                    Task<string> stderr = process.StandardError.ReadToEndAsync();
                    try {
                        process.WaitForExitAsync(token).GetAwaiter().GetResult();
                    } catch (OperationCanceledException) {
                        if (!process.HasExited) {
                            process.Kill(true);
                        }
                        process.WaitForExit();
                        throw;
                    }
                    string result = stdout.GetAwaiter().GetResult();
                    string errors = stderr.GetAwaiter().GetResult();
                    if (process.ExitCode != 0) {
                        throw new CompilationError($"error CCSC2005: Native linker setup or execution failed.\n{result}{errors}".TrimEnd());
                    }
                    return result;
                } catch (Win32Exception ex) {
                    throw new CompilationError($"error CCSC2005: Cannot start {info.FileName}: {ex.Message}");
                }
            }
        }
        
        private static CompilationError MissingToolchain() {
            return new("error CCSC2005: Install the Visual Studio x64 C++ Build Tools and Windows SDK, or use an x64 developer shell.");
        }
        
    }
    
}
