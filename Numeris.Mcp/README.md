# Numeris MCP

Local, read-only access to saved Numeris analytics for Codex and Claude Code.
This is a separate .NET 8 console program; it does not reference or launch WinUI.

## Use

After reloading the clients' MCP configuration (restart an existing client session if needed), ask explicitly, for example:

> Lue Numeriksesta finnvek.comin Google-hakuliikenne ajalta 1.–10.10.2026 ja kerro havainnot sekä datan puutteet.

`list_sites` lists known sites, with pagination. `read_report` accepts:

- `report`: one of the report names below.
- `domain`: requested domain/URL, or `all` when all sites were explicitly requested.
- `startDate`, `endDate`: inclusive `yyyy-MM-dd`, at most 366 days.
- `page`: optional normalized page path/URL for page, performance, or indexing reports.
- `limit`: 1–500 (default 100); `offset`: pagination offset (default 0).

Reports: `CloudflareDaily`, `WebAnalyticsDaily`, `GoogleDaily`, `GoogleQueries`,
`GooglePages`, `BingDaily`, `BingQueries`, `BingPages`, `WebAnalyticsPages`,
`PageSpeed`, `PageSpeedAudits`, `Crux`, `Indexing`, `Uptime`.

Responses include the source table, date range, matching row count, observed date
bounds, available fetch timestamp, report-specific units, and `nextOffset`.
Daily totals additionally return observed days per stored site property. Follow
pagination before claiming a complete result. Each call has its own consistent
read transaction; a Numeris sync between calls can change pagination results.
Missing rows/null metrics are not zero; observed days are not proof of API completeness.
Google daily totals use only `kind = 'daily'`, never overlapping query/page rows.
CrUX windows overlap. Indexing is the current stored state filtered by last-seen
date, not historical daily indexing. Reports describe these distinctions.

## Access boundaries

- Startup, MCP initialization and tool discovery do not open the database.
- Each tool opens the configured existing file with SQLite `Mode=ReadOnly`,
  private cache, no pooling, and `PRAGMA query_only=ON`.
- Schema 11 is required. The server never creates or migrates a database.
- SQL identifiers and projected columns come from a fixed report allowlist;
  user filters are SQL parameters. There is no arbitrary SQL or file-path tool.
- No reads of `connections.config`, raw JSON, CredentialVault, or provider APIs.
  Returned URL identities omit userinfo, query strings, and fragments. Page
  identity uses the application's linked `SiteIdentity` implementation.
- There are no sync, write, network-listener, or background analytics operations.
- Returned analytics enter the selected assistant's context. Local transport
  does not make the assistant's model processing local.

The clients' global instruction files and the server instructions require an
explicit human request for Numeris analytics. Editing Numeris source code is not
such a request. Tool descriptions repeat this condition. The server cannot itself
verify the human's conversation: the client enforces confirmations. Do not bypass
them using shell/SQLite, automatic approvals, or permission-bypass modes.

## Build and test

From the repository root:

```powershell
dotnet restore Numeris.Mcp.Tests/Numeris.Mcp.Tests.csproj --locked-mode
dotnet run --project Numeris.Mcp.Tests/Numeris.Mcp.Tests.csproj -c Release --no-launch-profile
dotnet publish Numeris.Mcp/Numeris.Mcp.csproj -c Release --no-restore -o "$env:LOCALAPPDATA\NumerisMcp"
```

The standalone console harness tests against a disposable fixture built from
the application's current schema, including MCP stdio calls, denied SQLite
writes, source/WAL byte preservation, filtering, pagination, missing values,
protected-field exclusion and incompatible schemas. It never opens the user's
database. An optional positional DLL path tests the installed server:

```powershell
dotnet run --project Numeris.Mcp.Tests/Numeris.Mcp.Tests.csproj -c Release --no-build -- "$env:LOCALAPPDATA\NumerisMcp\Numeris.Mcp.dll"
```

These projects are built independently of the WinUI solution; no application
startup or full WinUI test run is needed to validate this separate reader.

## Local client configuration

The current installation is `%LOCALAPPDATA%\NumerisMcp\Numeris.Mcp.exe`.
The configured database is `%LOCALAPPDATA%\Numeris\numeris.db` (unpackaged
Numeris). Packaged installations require their actual data path explicitly;
the server does not search for other databases or fall back to legacy data.
Configuration must contain expanded absolute paths, not `%LOCALAPPDATA%` literals.

Codex: `%USERPROFILE%\.codex\config.toml`, server `mcp_servers.numeris`,
with `command` pointing to the installed executable and
`args = ['--database', '<absolute database path>']`.
`default_tools_approval_mode = 'prompt'` requests tool confirmation.
`%USERPROFILE%\.codex\AGENTS.md` contains the explicit-request-only rule.

Claude Code: `numeris` is registered at user scope in `%USERPROFILE%\.claude.json`.
`%USERPROFILE%\.claude\settings.json` includes
`permissions.ask = ["mcp__numeris__*"]` alongside existing settings.
`%USERPROFILE%\.claude\CLAUDE.md` contains the explicit-request-only rule.

Registration/discovery can be checked without reading analytics:

```powershell
codex mcp get numeris
claude mcp get numeris
```

To disconnect, use `codex mcp remove numeris` and
`claude mcp remove numeris --scope user`. This does not delete Numeris data.

Configuration references: [Codex MCP settings](https://developers.openai.com/codex/config-reference/),
[Claude Code permissions](https://code.claude.com/docs/en/permissions),
[MCP C# SDK](https://modelcontextprotocol.github.io/csharp-sdk/concepts/getting-started.html).
