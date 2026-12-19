# PALs

<div align="center">
  <img src="bindoc/corefile/assets/somshi.svg" width="100%" alt="PALs" />
<p><sub>A peer-assisted learning web application for STI College Cubao students.</sub></p>

[![Liminal2468](https://img.shields.io/badge/GitHub-Liminal2468-181717?style=flat-square&logo=github)](https://github.com/Liminal2468)
[![KeiNerokami](https://img.shields.io/badge/GitHub-KeiNerokami-181717?style=flat-square&logo=github)](https://github.com/KeiNerokami)

</div>


PALs was a private project, developed by students of ITM302 from STI College Cubao s.y 2025-2027. As a research project striving to create something that would make students socialize more and learn more, with other students thats shares the same intrests. This serves as open-source of our project, to allow future developers to improve, integrate, and/or use this WebApp to their own projects.


## Project Overview

> **What is Pals?**
>
> PALs is a Peer-Assisted Learning services. It is a web application designed to help Senior High School students of STI College Cubao find tutors and study partners based on their academic needs, subjects, and availability. 

> [!NOTE]
> This project may require internet access. See [What is DBMAIN?](bindoc/dbmain-whatis.md) for deployment connectivity details.

> [!IMPORTANT]
> Previous PALs implementations and project files are preserved in [bindoc/corefile](bindoc/corefile) as historical references.

## Application architecture

The current application consists of two ASP.NET Core services:

| Project | Responsibility | Default local URL |
|---|---|---|
| [DBSERV](server/) | Authenticated API, database access, matching, sessions, chat, and administration | `http://127.0.0.1:8432` |
| [Mentos HOST](mentos/) | Browser UI and same-origin API facade; forwards trusted requests to DBSERV | `http://127.0.0.1:8000` |

Mentos must be able to reach DBSERV. The browser talks to Mentos, not directly
to the database. Active application code is C#/.NET 10; older Python and
Node/Vite implementations in the archive are historical references.

Current features include peer tutor/tutee discovery, learning requests and
scheduled sessions, messaging and moderation, resources, feedback, support
tickets, and administrator maintenance notices. Chat supports per-user message
hiding with an administrator archive and a read-only peer profile view.
Notification events have backend APIs; notification UI and push delivery are
not currently included.

> [!NOTE]
> For Tailscale setup and access requirements, see [What is APMAIN?](bindoc/apmain-whatis.md). For creating a feature branch, merging work, and the basic CI/CD process, see [Create a branch](bindoc/create-branch.md), [Merge a branch](bindoc/merge-branch.md), and [Basic CI/CD flow](bindoc/basic-cicdflow.md).

> [!NOTE]
> Tailscale is OPTIONAL. Another TLS-secured transport can be used between Mentos and DBSERV; Mentos does not connect directly to the database.

## Requirements

- Git and .NET SDK `10.0.400` or later
- MariaDB/MySQL database access
- Private HOST-to-DBSERV shared key for local service-to-service requests

## Quick start

Clone the repository using the URL provided by the project owner, then from
the repository root prepare local configuration:

```bash
cp server/config.example.yaml server/config.yaml
cp server/.example.env server/.env
cp mentos/config.example.yaml mentos/config.yaml
cp mentos/.example.env mentos/.env
```

Edit the local configuration:

1. Set database connection values in `server/config.yaml`.
2. Set `DB_PASSWORD`, `HOST_SHARED_KEY`, and `SHARED_SECRET` in
   `server/.env`. Use a private random value for `SHARED_SECRET`.
3. Set the same `HOST_SHARED_KEY` in `mentos/.env`.
4. Set `DBSERV_URL` in `mentos/config.yaml` to the DBSERV origin. The default
   is `http://127.0.0.1:8432`.

Before using database-backed features, review
[DBSERV database setup and schema guidance](server/database/DATABASE.md).
Schema changes are not applied automatically; use a database administrator
and follow the documented backup and migration procedure.

Start DBSERV in one terminal:

```bash
cd server
./run
```

Then start Mentos in a second terminal:

```bash
cd mentos
./run
```

Open `http://127.0.0.1:8000/`. The DBSERV health endpoint is
`http://127.0.0.1:8432/db/health`; Mentos health is
`http://127.0.0.1:8000/api/v1/health`. Press Ctrl-C in each terminal to stop
the service.

> [!IMPORTANT]
> PALs runs as two ASP.NET Core applications. Start DBSERV first, then Mentos in a second terminal. The default local URLs are `http://127.0.0.1:8432` for DBSERV and `http://127.0.0.1:8000` for Mentos.
>
> Before starting them, copy the example YAML and `.env` files as shown above. Set database and authentication secrets only in the ignored `.env` files, and use the matching HOST/DBSERV shared key in both applications. See [DBSERV setup](server/README.md) and [Mentos setup](mentos/README.md) for all settings. Never copy production secrets or production configuration into a local checkout.

## Build and test

Run the server and HOST test suite from the repository root:

```bash
dotnet test server-tests/MatchingAlgorithms.Tests.csproj
```

Publish a self-contained Linux x64 DBSERV build with:

```bash
dotnet publish server/Palsys.Server.csproj \
  -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=false -o /tmp/pals-server-publish
```

Publish Mentos for the installed .NET runtime with:

```bash
dotnet publish mentos/Mentos.Host.csproj \
  -c Release -o /tmp/pals-mentos-publish
```

For production deployment, follow the reviewed
[DBSERV and Mentos deployment procedure](bindoc/maindoc/notes/deploy.md).
Do not install a production release directly from a development checkout.

## Project documentation

- [DBSERV setup, API, and database docs](server/README.md)
- [Mentos setup and browser/API overview](mentos/README.md)
- [DBSERV API reference](server/API.md)
- [Database schema and migration guidance](server/database/DATABASE.md)
- [Deployment procedure](bindoc/maindoc/notes/deploy.md)
- [Basic CI/CD workflow](bindoc/basic-cicdflow.md)

## Configuration and security

Keep `.env` files, `config.yaml` files, passwords, shared keys, and
Data Protection keys out of source control. Example configuration files are
templates only; never copy production secrets into a local checkout. Blank or
omitted YAML settings are ignored, and process environment values take
precedence. `DB_PASSWORD`, `HOST_SHARED_KEY`, and `SHARED_SECRET` must be
provided through the environment or ignored `.env` files, not YAML.

Dummy accounts are for development and testing. Their sign-in and creation
are controlled by `DUMMY_ACCOUNT` in DBSERV configuration; see
[DBSERV setup documentation](server/README.md) for behavior and CLI commands.
