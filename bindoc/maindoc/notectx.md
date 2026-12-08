# Local .NET development context

The repository now contains two independent ASP.NET Core .NET 10 applications.
The required CLI version is `10.0.400`.

## MENTOS HOST

```bash
cd mentos
dotnet run --project Mentos.Host.csproj
```

Default listener: `http://127.0.0.1:8000`. The launcher equivalent is `./run`.

## DBSERV

```bash
cd server
dotnet run --project Palsys.Server.csproj
```

Default listener: `http://127.0.0.1:8432`. The launcher equivalent is `./run`.

Static assets for both applications live under their own `public/` directories.
Mentos also compiles its Razor views from `Views/`; the `webend/` layer is its
browser-facing backend boundary.

## Frontend source and runtime

`bindoc/corefile/PALs/PALs/` is the static PALs design/reference prototype. Its
pages may contain sample content and browser-local demo behavior; changes there
do not automatically update the deployed app.

The Mentos runtime dashboard is implemented in `mentos/Views/Pals/` and
`mentos/public/`. `SiteController` serves the Razor dashboard and authenticated
partials, while `mentos/public/scripts/live.js` loads account and feature data
through same-origin `/api/v1` endpoints. When synchronizing reference changes,
port the presentation and supported controls without replacing live data with
prototype fixtures or local-storage behavior.

The previous Node/Python implementation is recoverable from
[build/v2-nodeline/](../build/v2-nodeline/).
