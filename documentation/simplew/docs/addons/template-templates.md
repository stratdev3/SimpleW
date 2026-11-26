# Templates

<AddonMeta
    package="SimpleW.Templates"
    status="official"
    license="MIT"
    license-url="https://github.com/Stratdev3/SimpleW/blob/master/licence"
/>


The [`SimpleW.Templates`](https://www.nuget.org/packages/SimpleW.Templates) package provides a simple and efficient way to scaffold new
SimpleW modules, services, or projects using `dotnet new` templates.

It is designed to :
- Standardize module structure
- Reduce boilerplate
- Enforce SimpleW conventions
- Make it easy to create new extensions consistently

This module does **not** add any runtime dependency to SimpleW.


## Features

It allows you to :
- Generate ready-to-use SimpleW modules
- Create consistent project layouts
- Preconfigure `.csproj` files for SimpleW
- Bootstrap new modules in seconds
- Use `dotnet new` with SimpleW-specific templates


## Installation

Install the templates package using :

```bash
dotnet new install SimpleW.Templates
```

See the [changelog](./template-templates-changelog.md)

You can browse all the available templates :

```bash
dotnet new list simplew
```


## Available Templates

### simplew-minimal

The `simplew-minimal` template generates a **minimal SimpleW application** with the smallest possible setup.
It's based on the [getting started](../guide/getting-started.md#minimal-example) minimum example.

**Create a project**

```bash
# creates a new folder "MySimpleWApp" with the minimal template
dotnet new simplew-minimal -n MySimpleWApp
cd MySimpleWApp

# run it
dotnet run MySimpleWApp.csproj --framework net10.0
```


### simplew-controller

The `simplew-controller` template generates a **SimpleW application with controllers**.
It's based on the [getting started](../guide/getting-started.md#controller-example) controller example.

**Create a project**

```bash
# creates a new folder "MySimpleWAppController" with the controller template
dotnet new simplew-controller -n MySimpleWAppController
cd MySimpleWAppController

# run it
dotnet run MySimpleWAppController.csproj --framework net10.0
```


### simplew-aspnetcore

The `simplew-aspnetcore` template generates a **SimpleW application similar to AspNet Core**.

**Create a project**

```bash
# creates a new folder "MySimpleWAppNetCore" with the aspnetcore template
dotnet new simplew-aspnetcore -n MySimpleWAppNetCore
cd MySimpleWAppNetCore

# run it
dotnet run MySimpleWAppNetCore.csproj --framework net10.0
```


### simplew-stack

The `simplew-stack` is the most advanced template that provides a full feature web application:
- a REST API.
- consume by an Vuetify SPA

Thanks to the [NpmTooling Addons](./helper-npmtooling.md) just use visual studio for the development and the publication.

**Prerequisites**

- .NET SDK 10 for the commands below. The generated project targets .NET 8, 9 and 10; select the framework explicitly when running or publishing.
- Node.js 22.12 or later and npm on your `PATH`, including when launching from an IDE. Both are needed for development and publication.

**Create a project**

```bash
# creates a new folder "MySimpleWAppStack" with the Stack template
dotnet new simplew-stack -n MySimpleWAppStack
cd MySimpleWAppStack

# starts the API and the Vite development server
dotnet run --project MySimpleWAppStack.csproj --framework net10.0
```

The API listens on port `2015`. NpmTooling installs missing client dependencies with `npm ci --include=dev`, starts `npm run dev` in `client`, and opens the browser when Vite is ready. Use the frontend URL printed in the logs; its port is selected by Vite.

The home page calls `/api/test/helloworld` to display a welcome message and `/api/test/counter` to display and refresh a server-side counter.

**Project layout**

| Path | Purpose |
| --- | --- |
| `Program.cs` | Configures SimpleW, NpmTooling and the `/api` controller prefix. |
| `controllers/TestController.cs` | Sample welcome message and counter endpoints. |
| `client/src/` | Vue pages, layouts, components, router and styles. |
| `client/public/` | Static assets copied into the frontend build. |
| `client/vite.config.js` | Vite and Vuetify configuration. |
| `MySimpleWAppStack.csproj` | .NET dependencies and shared frontend settings. |

The project sets `SimpleWNpmSourcePath` to `client` and `SimpleWNpmApiBaseUrl` to `/api`. NpmTooling supplies the API address through `VITE_SIMPLEW_API_URL`, which `client/src/config.js` reads. In development, the browser calls SimpleW directly and NpmTooling enables CORS for the discovered frontend origin.

**Publish and run**

```bash
dotnet publish MySimpleWAppStack.csproj -c Release --framework net10.0 -o ./publish
dotnet ./publish/MySimpleWAppStack.dll
```

Publication runs `npm ci --include=dev` and `npm run build`, then copies the compiled frontend into `publish/wwwroot`. Deploy the whole `publish` directory. The published application serves the frontend and API together on port `2015`; open `http://localhost:2015` when running locally. Node.js, npm and Vite are not required on the deployment machine; the command above requires the .NET 10 runtime.

See [NpmTooling](./helper-npmtooling.md) for API address configuration, development options and deployment details.
