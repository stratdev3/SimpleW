using System.Net;
using SimpleW;
using SimpleW.Observability;
using SimpleW.Helper.NpmTooling;


namespace ModuleName {

    /// <summary>
    /// MainProgram
    /// </summary>
    internal class Program {

        /// <summary>
        /// Logger
        /// </summary>
        private static readonly ILogger _log = new Logger<Program>();

        /// <summary>
        /// Program Entry Point
        /// </summary>
        /// <param name="args"></param>
        static async Task Main(string[] args) {

#if DEBUG
            Log.SetSink(Log.ConsoleWriteLine, LogLevel.Trace);
#endif

            // server
            SimpleWServer server = new(IPAddress.Any, 2015);

            server.OnStateChanged((s, state) => {
                _log.Info($"Server {s.Port} state: {state}");
            });

            server.UseNpmToolingModule();

            server.MapControllers<Controller>("/api");

            await server.RunAsync();
            Environment.Exit(0);
        }

    }

}
