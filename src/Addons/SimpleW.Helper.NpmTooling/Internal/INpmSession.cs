namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// A running frontend, either owned by this backend or attached over local IPC.
    /// </summary>
    internal interface INpmSession : IAsyncDisposable {
        bool HasExited { get; }
        int ExitCode { get; }
        Task WaitAsync(CancellationToken token);
    }

}
