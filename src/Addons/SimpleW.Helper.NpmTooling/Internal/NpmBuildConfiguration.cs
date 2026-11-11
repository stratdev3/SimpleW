using System.Reflection;


namespace SimpleW.Helper.NpmTooling.Internal {

    /// <summary>
    /// Shared MSBuild settings embedded in the application during compilation.
    /// </summary>
    /// <param name="SourcePath">Absolute frontend source directory used during development.</param>
    /// <param name="PublishPath">Frontend directory relative to the deployed application.</param>
    /// <param name="ApiBaseUrl">API path or absolute HTTP(S) URL passed to the frontend.</param>
    /// <param name="IsPublished">Whether the application contains the publication marker.</param>
    internal sealed record NpmBuildConfiguration(string SourcePath, string PublishPath, string ApiBaseUrl, bool IsPublished) {

        /// <summary>
        /// Reads the application's configuration and publication marker together, without external settings files.
        /// </summary>
        /// <param name="application">Entry assembly containing the generated metadata.</param>
        /// <returns>The required frontend settings and the application's publication state.</returns>
        /// <exception cref="InvalidOperationException">The assembly or a required setting is missing.</exception>
        internal static NpmBuildConfiguration Read(Assembly? application) {
            AssemblyMetadataAttribute[] metadata = application?.GetCustomAttributes<AssemblyMetadataAttribute>().ToArray() ?? [];

            // Require a nonempty setting so missing build targets fail with an actionable error.
            string Required(string key) {
                string? value = metadata.FirstOrDefault(attribute => attribute.Key == key)?.Value;
                if (string.IsNullOrEmpty(value)) {
                    throw new InvalidOperationException($"SimpleW.Helper.NpmTooling: missing '{key}' in the application assembly. Configure the frontend paths and API URL in the application's .csproj and rebuild with the SimpleW.Helper.NpmTooling NuGet package.");
                }
                return value;
            }

            return new NpmBuildConfiguration(
                Required("SimpleW.Npm.SourcePath"),
                Required("SimpleW.Npm.PublishPath"),
                Required("SimpleW.Npm.ApiBaseUrl"),
                metadata.Any(attribute => attribute.Key == "SimpleW.Published" && attribute.Value == "true")
            );
        }

    }

}
