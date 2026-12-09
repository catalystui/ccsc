using System;
using System.CommandLine;
using System.Threading;
using System.Threading.Tasks;

namespace Catalyst.CCSC {

    /// <summary>
    /// The main entry point for the Catalyst C# Compiler (ccsc).
    /// </summary>
    public static class Program {

        /// <summary>
        /// The main entry point for the Catalyst C# Compiler (ccsc).
        /// </summary>
        /// <param name="args">The command line arguments passed to the compiler.</param>
        /// <returns><c>0</c> if the command succeeds, otherwise a non-zero exit code.</returns>
        public static async Task<int> Main(string[] args) {
            RootCommand rootCommand = new("Catalyst C# Compiler (ccsc)");
            rootCommand.SetAction(RunRootCommandAsync);
            return await rootCommand.Parse(args).InvokeAsync();
        }

        /// <summary>
        /// Prints the root command description.
        /// </summary>
        /// <param name="parseResult">The parsed command line.</param>
        /// <param name="cancellationToken">The token for cancelling the command.</param>
        /// <returns>The command exit code.</returns>
        private static async Task<int> RunRootCommandAsync(ParseResult parseResult, CancellationToken cancellationToken) {
            string? description = parseResult.CommandResult.Command.Description;
            await parseResult.InvocationConfiguration.Output.WriteLineAsync(description.AsMemory(), cancellationToken);
            return 0;
        }

    }

}
