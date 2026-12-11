# Repository directory and file map

PALs is a private peer-assisted learning application organized around two
active ASP.NET Core .NET 10 projects and a separate documentation archive.

## Top level

- `README.md` — project overview, prerequisites, startup sequence, and deployment notes.
- `LICENSE` — repository license.
- `SECURITY-REVIEW.md` — repository security review notes.
- `SFN.md` — project-specific notes.
- `TESTLOG.md` — test execution log.
- `mentos/` — browser-facing MENTOS HOST application.
- `server/` — database-facing DBSERV application.
- `server-tests/` — xUnit and smoke-test projects for active server behavior.
- `public/` — repository-level public assets, if used for shared static content.
- `storage/` — local runtime or persistent application storage.
- `bindoc/` — historical implementation archives and maintained documentation.

## Active applications

### MENTOS HOST

`mentos/` is the browser-facing ASP.NET Core host. It serves the protected
frontend, exposes the `/api/v1` façade, and forwards service requests to
DBSERV.

- `mentos/Mentos.Host.csproj` — .NET project definition.
- `mentos/Program.cs` — application startup and middleware configuration.
- `mentos/Controllers/` — MVC and `/api/v1` route handlers.
- `mentos/Webend/` — shared HOST-to-DBSERV client and session/auth support.
- `mentos/webend/` — HOST boundary documentation and isolation middleware.
- `mentos/Views/` — Razor layouts and page views.
- `mentos/Views/Admin/` — compiled Razor views for the administrator interface;
  the former `mentos/admin-interface/` asset folder is now `mentos/admin/`.
- `mentos/admin/` — administrator static assets and supporting files.
- `mentos/public/` — browser static assets served by the HOST.
- `mentos/api/` — isolated HOST API utility area and its documentation.
- `mentos/Configuration/` — YAML environment loading.
- `mentos/run` — local launcher.
- `mentos/install.sh` — Linux systemd installation script.
- `mentos/pals.service` — systemd unit template.
- `mentos/README.md` — setup and runtime documentation.
- `mentos/config.example.yaml` — non-secret configuration template.
- `mentos/.example.env` — safe environment-variable template.

Configuration and secrets must remain in ignored local files. Do not add real
database passwords or shared keys to this map or to source documentation.
Generated build directories such as `mentos/bin/`, `mentos/obj/`, and
`mentos/publish/` are runtime output and are not source boundaries.

### DBSERV

`server/` is the ASP.NET Core database and authentication service.

- `server/Palsys.Server.csproj` — .NET project definition.
- `server/Program.cs` — application startup and middleware configuration.
- `server/ServerCli.cs` — command-line and privileged local operations.
- `server/Controllers/` — database, developer, support, and service endpoints.
- `server/Data/` — parameterized data access, matching, chat, and retention logic.
- `server/Identity/` — ASP.NET Identity, TOTP/MFA, email, migrations, and verification.
- `server/Services/` — developer user-management service boundary.
- `server/Configuration/` — YAML environment loading.
- `server/authentication/` — standalone TOTP and SES reference projects.
- `server/database/` — database documentation, configuration, keys, and schemas.
- `server/database/schema/` — numbered MariaDB migration scripts.
- `server/implementation/` — implementation notes grouped by active feature area.
- `server/public/` — restricted static developer-interface assets.
- `server/src/` — local privileged shell utilities.
- `server/run` and `server/run-published` — local executable launchers.
- `server/install-service.sh` — Linux systemd installation script.
- `server/pals.service` and `server/palsys.service` — service unit templates.
- `server/README.md` — setup, database, identity, MFA, and route documentation.
- `server/API.md` — API contract reference.
- `server/config.example.yaml` — non-secret configuration template.
- `server/.example.env` — safe environment-variable template.
- `server/UserManagement.http` and `server/support-tickets.http` — manual HTTP requests.

Generated build and publish directories such as `server/bin/`, `server/obj/`,
and `server/publish/` are build artifacts, not source boundaries.

## Tests

- `server-tests/MatchingAlgorithms.Tests.csproj` — test project covering shared
  server and HOST behavior.
- `server-tests/` — focused C# test sources for authentication, matching,
  chat, resources, telemetry, support, and account policy.
- `server-tests/email-smoke/EmailSenderSmoke.csproj` — opt-in SES smoke-test project.
- `server-tests/email-smoke/README.md` — explicit sender safety and consent requirements.
- `server/authentication/totp-cs/tests/Totp.Tests/Totp.Tests.csproj` — TOTP parity tests.
- `server/authentication/vf-sender-cs/` — standalone AWS SES sender reference project.

## Documentation and archives

- `bindoc/filels.md` — older repository file-map information retained for context.
- `bindoc/maindoc/project.md` — short active-project architecture summary.
- `bindoc/maindoc/workflow.md` — frontend-to-backend implementation workflow.
- `bindoc/maindoc/flows/` — Mermaid architecture and authentication flow maps.
- `bindoc/maindoc/notes/` — historical reports and implementation notes.
- `bindoc/maindoc/notes/curls.md` — curl examples for public Mentos requests,
  private DBSERV health, and HTTP response meanings.
- `bindoc/maindoc/ports.md` — service port information.
- `bindoc/maindoc/keygen-howto.md` — shared-key setup guidance.
- `bindoc/maindoc/notectx.md` — context and terminology notes.
- `bindoc/markdown/` — architecture, operations, security, library, and algorithm notes.
- `bindoc/basic-cicdflow.md` — basic branch and CI/CD guidance.
- `bindoc/create-branch.md` — branch creation guidance.
- `bindoc/merge-branch.md` — merge guidance.
- `bindoc/build/` — preserved build and migration-line artifacts.
- `bindoc/build/v2-nodeline/` — archived Node implementation and documentation.
- `bindoc/build/v2-nodeline/builddocs/schemas/` — historical schema copies.
- `bindoc/corefile/` — previous PALs interface assets and preserved reference material.
- `bindoc/pdf/` — stored project PDF material.
- `bindoc/schema/donotuse.sql` — legacy schema artifact; do not treat it as an active migration.
- `bindoc/testdoc/` — archived prototypes and test documentation.
- `bindoc/v1/` — V1 source archives and recovery snapshots.

The active database migrations are in `server/database/schema/`. The Node-line
copies under `bindoc/build/` are historical references, not live runtime source.
