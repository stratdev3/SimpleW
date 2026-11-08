# SimpleW.Templates

[![website](https://raw.githubusercontent.com/stratdev3/SimpleW/refs/heads/master/documentation/simplew/docs/public/simplew-og.png)](https://simplew.net)

[![License](https://img.shields.io/badge/license-MIT-7737d1.svg)](https://github.com/Stratdev3/SimpleW/blob/master/licence)
[![NuGet](https://img.shields.io/nuget/v/SimpleW.Templates?color=7737d1&label=version&logo=NuGet)](https://www.nuget.org/packages/SimpleW.Templates)
[![Downloads](https://img.shields.io/nuget/dt/SimpleW.Templates?color=7737d1&label=downloads&logo=NuGet)](https://www.nuget.org/packages/SimpleW.Templates)

<br/>
[![Linux](https://github.com/stratdev3/SimpleW/actions/workflows/build-linux.yml/badge.svg)](https://github.com/stratdev3/SimpleW/actions/workflows/build-linux.yml)
[![MacOS](https://github.com/stratdev3/SimpleW/actions/workflows/build-macos.yml/badge.svg)](https://github.com/stratdev3/SimpleW/actions/workflows/build-macos.yml)
[![Windows (Visual Studio)](https://github.com/stratdev3/SimpleW/actions/workflows/build-windows.yml/badge.svg)](https://github.com/stratdev3/SimpleW/actions/workflows/build-windows.yml)

### Features

Dotnet templates based on SimpleW.

## Documentation

To check out docs, visit [simplew.net](https://simplew.net).

Install the templates package using :

```sh
dotnet new install SimpleW.Templates
```

You can browse all the available templates :

```sh
dotnet new list simplew
```

Create the minimal template :

```sh
# creates a new folder "MySimpleWApp" with the minimal template
dotnet new simplew-minimal -n MySimpleWApp
cd MySimpleWApp

# run it
dotnet run
```

Create the Stack template with a SimpleW REST API and a Vue, Vue Router, Vuetify and Vite client :

```sh
dotnet new simplew-stack -n MySimpleWAppStack
cd MySimpleWAppStack
dotnet run --project MySimpleWAppStack.csproj --framework net10.0
```

These commands require the .NET 10 SDK, Node.js 22.12 or later, and npm on your `PATH`. NpmTooling installs missing client dependencies, starts Vite and opens the browser. The API listens on port `2015`.

Publish the API and compiled client together :

```sh
dotnet publish MySimpleWAppStack.csproj -c Release --framework net10.0 -o ./publish
dotnet ./publish/MySimpleWAppStack.dll
```

Deploy the whole `publish` directory, including `wwwroot`. The published application serves both the frontend and API; Node.js and npm are only needed during development and publication. The command above requires the .NET 10 runtime on the deployment machine.

See the [Stack template documentation](https://simplew.net/addons/template-templates#simplew-stack) for the project layout and configuration.

## Changelog

Detailed changes for each release are documented in the [CHANGELOG](https://github.com/stratdev3/SimpleW/blob/master/release.md).

## Contribution

Feel free to report issue.

## License
This library is under the MIT License.
