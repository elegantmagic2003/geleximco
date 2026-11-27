# Repository Guidelines

## Project Structure & Module Organization

- `src/Ioc.Api/`: ASP.NET Core API and SignalR telemetry. Keep HTTP handlers in `Endpoints/`, business logic in `Services/`, models in `Domain/`, authorization in `Security/`, and EF Core entities/migrations in `Persistence/`. `Data/` contains GeoJSON.
- `web/src/`: React/TypeScript dashboard, with route screens in `pages/`, shared UI in `components/`, application contexts in `app/`, helpers in `lib/`, and images in `assets/`.
- `tests/Ioc.Api.Tests/`: backend unit and integration tests.
- `infrastructure/`: MediaMTX and Seq configuration/scripts; `compose.yaml` defines local infrastructure.

## Build, Test, and Development Commands

Use .NET SDK 10, Node.js LTS, and Docker Desktop with Linux containers. Run commands from the repository root; use `npm.cmd` on Windows if PowerShell blocks `npm`.

- `dotnet tool restore` and `dotnet restore Ioc.slnx`: restore EF tooling and .NET dependencies.
- `npm --prefix web ci`: install locked frontend dependencies.
- `docker compose up -d --wait`: start PostgreSQL/PostGIS, MediaMTX, and Seq.
- `dotnet watch --project src/Ioc.Api run`: run the API on port 5080 with reload.
- `npm --prefix web run dev`: serve the dashboard on port 5173.
- `dotnet build Ioc.slnx` and `npm --prefix web run build`: build backend and frontend.
- `npm --prefix web run type-check`: check TypeScript.
- `dotnet test tests/Ioc.Api.Tests/Ioc.Api.Tests.csproj`: run backend tests.

## Coding Style & Naming Conventions

Match existing code: C# uses four spaces, file-scoped namespaces, PascalCase types/methods, and `I`-prefixed interfaces. TypeScript/TSX uses two spaces, double quotes, semicolons, PascalCase components, and camelCase functions/variables. Preserve nullable C# and strict TypeScript checks. No dedicated formatter or linter is configured.

## Testing Guidelines

Use xUnit, `*Tests.cs` classes, and descriptive underscore-separated test names. Add regression coverage for changed behavior. PostGIS tests skip unless `IOC_TEST_DATABASE` points to a disposable database with `_e2e_` in its name; never use the application database. No coverage threshold or frontend test runner is configured; check frontend types/build and manually exercise affected screens.

## Commit & Pull Request Guidelines

History mixes short descriptions with occasional `feat:`/`refactor` prefixes. Prefer concise, imperative, specific subjects. PRs should describe behavior changes, link relevant issues, list validation, and include screenshots for UI changes. Explain migrations and configuration changes.

## Configuration & Domain Rules

Keep credentials in .NET User Secrets and `web/.env.local`; use `web/.env.example` as a template. Preserve backend permission checks. Altitudes use absolute WGS84 ellipsoid meters. `IUaGateway` is the integration boundary; current UAV behavior uses a simulator.
