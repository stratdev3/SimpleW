using SimpleW;
using SimpleW.Helper.NpmTooling;


namespace example;

internal sealed class NpmToolingScenario : IScenario {

    public string Name => "npm";

    public string Description => "Start an existing Vite frontend with direct AJAX calls to SimpleW.";

    public string Usage => "";

    public Task RunAsync(ExampleArguments arguments, CancellationToken cancellationToken) {
        arguments.EnsureAllowed();

        // The npm helper opens the frontend only after it is ready.
        bool openBrowser = arguments.BrowserEnabled;
        arguments.ConfigureBrowser(false, arguments.BrowserPath);

        SimpleWServer server = ExampleServer.Create(arguments);
        server.MapGet("/api/hello", () => new {
            message = "Hello from SimpleW!",
            utc = DateTimeOffset.UtcNow
        });

        server.UseNpmToolingModule(options => {
            options.OpenBrowser = openBrowser;
            // Keep the frontend warm while restarting the .NET backend (Windows/Linux).
            options.NpmKeepAlive = true;
            options.NpmIdleTimeout = TimeSpan.FromMinutes(30);
        });

        ExampleConsole.Info("The frontend address will be detected automatically from its startup output.");
        ExampleConsole.Info("The helper passes the actual API address through SIMPLEW_API_URL and VITE_SIMPLEW_API_URL.");
        ExampleConsole.Info("npm survives backend restarts and stops after 30 minutes without a backend. Configure NpmIdleTimeout for a shorter delay.");
        return ExampleServer.RunAsync(server, "http", arguments, cancellationToken);
    }

}
