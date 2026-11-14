# Changelog

## v26.2.0 / Unreleased

Initial release.

### feature

- Add .NET 11 support.
- Run and supervise an npm development server alongside SimpleW, with logging and optional persistence across backend restarts.
- Configure the frontend API URL and development CORS automatically.
- Build and include frontend assets during `dotnet publish`.
- Serve the compiled frontend in production with SPA routing fallback.
