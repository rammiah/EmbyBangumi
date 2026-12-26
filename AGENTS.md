# Repository Guidelines

## Project Structure

- `src/EmbyBangumi/` contains the .NET 8 Emby plugin. `Plugin.cs` registers it, `Providers.cs` handles metadata and artwork, and `Core.cs` contains settings, SQLite storage, and episode mapping.
- The partial `Client` class spans `Client.cs`, `SeasonPosters.cs`, and `Translation.cs`. Keep provider-specific requests in the corresponding file.
- `Web/config.html` and `Web/config.js` under the plugin directory are embedded admin page resources.
- `tests/` contains xUnit tests. `dev/` provides a console harness for offline checks and live lookups.

## Build, Test, and Development

Use the .NET 10 or 11 SDK with the .NET 10 runtime for tests and the harness. Run commands from the repository root.

- Bump the patch version in `src/EmbyBangumi/EmbyBangumi.csproj` once per plugin change, including embedded admin resources. After packaging, verify that `dist/EmbyBangumi.dll` has the new assembly version.
- `dotnet restore` restores solution dependencies.
- `dotnet build -c Release` builds all three projects.
- `dotnet test tests -c Release` runs the complete xUnit suite.
- `dotnet run --project dev -- 65942` previews live season mappings. Append `--posters 2` to check second-season artwork.
- `./package.sh` merges dependencies into `dist/EmbyBangumi.dll`. See `README.md` for ILRepack installation and the optional `EmbyDir` override.

## Coding Style

Use four-space indentation, file-scoped C# namespaces, PascalCase for types and methods, and camelCase for parameters and locals. Preserve uppercase configuration names such as `TVDB_API_KEY` across settings, the admin page, and `.env.example`. Run `dotnet format whitespace EmbyBangumi.sln --no-restore` after restoring dependencies.

## Testing Guidelines

Name tests for observable behavior, following `IsolatesSpecialsAndReusesDetails`. Use `[Theory]` for input variants and fake HTTP handlers for repeatable provider tests. Cover same-day specials, season boundaries, and cache reuse when changing matching logic. No coverage threshold is configured.

## Commits and Pull Requests

The initial commit uses a concise descriptive subject. Follow that style. Include the behavior change, relevant issue links, and test results in pull requests. Add screenshots for admin page changes and before-and-after episode mappings for numbering fixes.

## Configuration and Secrets

Use `.env.example` as a template for local `.env` settings. Keep credentials, databases, and build outputs out of commits. Live translation and terminology extraction may incur charges.
