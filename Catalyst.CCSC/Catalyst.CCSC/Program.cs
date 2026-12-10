using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Catalyst.CCSC.Backend;
using Catalyst.CCSC.Frontend;

namespace Catalyst.CCSC {

    /// <summary>
    /// The main entry point for the Catalyst C# Compiler (ccsc).
    /// </summary>
    public static class Program {

        private static readonly Argument<string?> _source = new("source") {
            Description = "C# source file to compile.", Arity = ArgumentArity.ZeroOrOne
        };

        private static readonly Option<string?> _output = new("--output", "-o") {
            Description = "Output path for the native object or, with --ir-only, the LLVM IR."
        };

        private static readonly Option<string?> _emitIr = new("--emit-ir") {
            Description = "Also write LLVM IR to this path."
        };

        private static readonly Option<string?> _arch = new("--arch") {
            Description = "Object architecture (host or x64). Defaults to host."
        };

        private static readonly Option<bool> _irOnly = new("--ir-only") {
            Description = "Write verified LLVM IR without generating a native object."
        };

        /// <summary>
        /// The main entry point for the Catalyst C# Compiler (ccsc).
        /// </summary>
        /// <param name="args">The command line arguments passed to the compiler.</param>
        /// <returns><c>0</c> if the command succeeds, otherwise a non-zero exit code.</returns>
        public static async Task<int> Main(string[] args) {
            RootCommand rootCommand = new("Catalyst C# Compiler (ccsc)");
            rootCommand.Arguments.Add(_source);
            rootCommand.Options.Add(_output);
            rootCommand.Options.Add(_emitIr);
            rootCommand.Options.Add(_irOnly);
            rootCommand.Options.Add(_arch);
            rootCommand.SetAction(RunRootCommandAsync);
            return await rootCommand.Parse(args).InvokeAsync();
        }

        /// <summary>
        /// Compiles a source file to verified LLVM IR or a host-native object.
        /// </summary>
        /// <param name="parseResult">The parsed command line.</param>
        /// <param name="cancellationToken">The token for cancelling the command.</param>
        /// <returns>The command exit code.</returns>
        private static async Task<int> RunRootCommandAsync(ParseResult parseResult, CancellationToken cancellationToken) {
            string? source = parseResult.GetValue(_source);
            string? ir = parseResult.GetValue(_emitIr);
            string? output = parseResult.GetValue(_output);
            string? arch = parseResult.GetValue(_arch);
            bool irOnly = parseResult.GetValue(_irOnly);
            TextWriter diagnostics = parseResult.InvocationConfiguration.Error;
            if (source == null && output == null && ir == null && arch == null && !irOnly) {
                await parseResult.InvocationConfiguration.Output.WriteLineAsync(parseResult.CommandResult.Command.Description.AsMemory(), cancellationToken);
                return 0;
            }
            try {
                if (source == null) {
                    throw new CompilationError("error CCSC0002: Expected a C# source file.");
                }
                if (arch is not (null or "host" or "x64")) {
                    throw new CompilationError($"error CCSC0002: Unknown architecture '{arch}'. Expected host or x64.");
                }
                source = Path.GetFullPath(source);
                if (irOnly) {
                    if (ir != null && output != null) {
                        throw new CompilationError("error CCSC0002: Use only one IR output path with --ir-only.");
                    }
                    ir ??= output ?? Path.ChangeExtension(source, ".ll");
                    output = null;
                } else {
                    output = Path.GetFullPath(output ?? Path.ChangeExtension(source, OperatingSystem.IsWindows() ? ".obj" : ".o"));
                }
                if (ir != null) {
                    ir = Path.GetFullPath(ir);
                }
                StringComparer paths = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
                if (paths.Equals(output, source) || paths.Equals(ir, source) || paths.Equals(ir, output)) {
                    throw new CompilationError("error CCSC0002: Source, object and IR paths must be distinct.");
                }
                string text = await File.ReadAllTextAsync(source, cancellationToken);
                List<SourceMethod>? methods = SourceCompiler.Bind(source, text, diagnostics, cancellationToken);
                if (methods == null) {
                    return 1;
                }
                using IrModule compiled = IrModule.Generate(source, methods, cancellationToken);
                // Capture the portable module before object emission supplies a target data layout.
                string? irText = ir == null ? null : compiled.Module.PrintToString();
                if (output != null) {
                    WriteOutput(output, temp => {
                        ObjectEmitter.Emit(compiled.Module, temp, arch == "x64");
                        if (ir != null) {
                            WriteOutput(ir, path => File.WriteAllText(path, irText));
                        }
                    });
                } else {
                    WriteOutput(ir!, path => File.WriteAllText(path, irText));
                }
                return 0;
            } catch (CompilationError error) {
                await diagnostics.WriteLineAsync(error.Message, cancellationToken);
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                or DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) {
                await diagnostics.WriteLineAsync($"error CCSC0001: {error.Message}", cancellationToken);
            }
            return 1;
        }

        private static void WriteOutput(string path, Action<string> write) {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                write(temp);
                File.Move(temp, path, true);
            } finally {
                File.Delete(temp);
            }
        }

    }

}
