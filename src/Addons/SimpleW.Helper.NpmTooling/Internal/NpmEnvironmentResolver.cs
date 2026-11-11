namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// Selects the runtime mode independently of the build configuration and process environment.
    /// </summary>
    internal static class NpmEnvironmentResolver {

        /// <summary>
        /// Explicit options take precedence over the publication marker on the application assembly.
        /// Unmarked applications use development mode.
        /// </summary>
        /// <param name="configuredEnvironment">Explicit hosting mode or automatic detection.</param>
        /// <param name="isPublished">Whether the application contains the publication marker.</param>
        /// <returns>The explicit mode, or the mode selected from the publication marker.</returns>
        internal static NpmEnvironment Resolve(NpmEnvironment configuredEnvironment, bool isPublished) {
            if (configuredEnvironment != NpmEnvironment.AutoDetect) {
                return configuredEnvironment;
            }
            return isPublished ? NpmEnvironment.Production : NpmEnvironment.Development;
        }

    }

}
