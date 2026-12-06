# Changelog

## v26.2.0 / _(2026-12-06)_

Initial release of `SimpleW.Helper.NpmTooling`.

### feature

- Run and supervise an npm development server alongside SimpleW, with logging and optional persistence across backend restarts.
- Configure the frontend API URL and development CORS automatically, allowing credentials for the discovered frontend origin.
- Pass `SIMPLEW_ENVIRONMENT` and `VITE_SIMPLEW_ENVIRONMENT` to the frontend process as `development` during development and `production` during publication.
- Expose `NpmBuildConfiguration.Read(Assembly?)` to read the embedded frontend settings and publication marker.
- Build and include frontend assets during `dotnet publish`.
- Serve the compiled frontend in production through the static-file module and assets, with SPA routing fallback.
