namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// A running frontend, either owned by this backend or attached over local IPC.
    /// </summary>
    internal interface INpmSession : IAsyncDisposable {
        /// <summary>Gets whether the frontend process or its supervision connection has ended.</summary>
        bool HasExited { get; }
        /// <summary>Gets the reported exit code, when available after the session ends.</summary>
        int ExitCode { get; }
        /// <summary>Waits for the session to end without disposing it when the wait is canceled.</summary>
        /// <param name="token">Cancellation token for this wait.</param>
        /// <returns>A task that completes when the session ends, or faults on a supervision failure.</returns>
        Task WaitAsync(CancellationToken token);
    }

}
