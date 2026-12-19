# Mentos HOST

Mentos is the PALs HOST application, now initialized as an ASP.NET Core .NET
10 project targeting CLI version `10.0.400`.

## Structure

- [`public/`](public/) contains static assets and login components.
- [`Views/Site/`](Views/Site/) and [`Views/Pals/`](Views/Pals/) contain the
  Razor-rendered site pages and allowlisted PALs partials.
- [`Program.cs`](Program.cs) configures MVC, session authentication, rate
  limiting, and static files.
- [`Controllers/`](Controllers/) exposes the `/api/v1` frontend façade. Business
  data is requested from DBSERV over the private `DBSERV_URL` connection and
  authenticated with `HOST_SHARED_KEY`.
- [`Mentos.Host.csproj`](Mentos.Host.csproj) is the .NET project entrypoint.

The old Python/Flask and Node/Vite runtime files were removed from the active
HOST tree after the Node-line archive was created.

## Run locally

```bash
cp config.example.yaml config.yaml
cp .example.env .env
# Set HOST_SHARED_KEY in .env to match server/.env.
./run
```

The default listener is `http://127.0.0.1:8000`. Override it with
`BIND_ADDRESS` and `PORT`, or set them in `config.yaml`. `DBSERV_URL` is read
from YAML; `HOST_SHARED_KEY` is read only from `.env` or the process
environment. Secret values in YAML are ignored, and process environment values
take precedence.

The browser routes are `/`, `/faqs`, `/contactsupport`, `/pals`, and `/admin`.
`/pals` and `/pals/partial/{name}` require a validated DBSERV session. The
partial route accepts only the fixed view names defined in `SiteController`.
The Messages sidebar provides in-app conversations between students. Admin
chat moderation data is available through the protected `/admin/api/chat/`
routes. Conversations, support tickets, and announcements render a safe subset
of Markdown (including emphasis, links, lists, and code); raw HTML and embedded
images are displayed as text, and links are limited to HTTP or HTTPS.
The PALs homepage opens in the tutor-oriented view and shows open peer-learning
requests. **Find Tutees** lists all active open requests; student peer accounts
can offer support without a separate tutor-mode switch or verified tutor
subject. **Find Tutors** remains available for students seeking help and shows
matches to their own requests. Students can use both perspectives from the
same account; accounts use the same interface and no longer have mode-switch
controls.

`/admin` serves the developer interface through compiled Razor views in
`Views/Admin/`, with static assets in `admin/`. The public `/admin/*.html`
routes remain compatible with the existing dashboard navigation and fragment
loader. Dashboard pages and dashboard-only assets are served only after Mentos
verifies a trusted developer session through DBSERV's `/dev/session` endpoint.
Identity cookies are forwarded only to DBSERV and scoped to `/admin` in the
browser.

Requests, reports, and chat moderation use explicit same-origin Mentos routes
under `/admin/api/`; Mentos maps the dashboard's allowlisted menu API paths to
the corresponding DBSERV `/dev/` endpoints. Admin sign-in always requires
email and password, followed by TOTP. First-time learner onboarding collects
the student's name, section, grade, and learning interests before granting
access to the rest of the PALs interface. Setup sessions are time-limited;
confirmation issues a non-sliding five-day trusted session. TOTP codes are replay-protected. Mutating proxy
requests require the PALs same-origin, and login/MFA endpoints are
rate-limited.

The API route contract remains under `/api/v1`:

- `/api/v1/health`
- `/api/v1/session`
- `/api/v1/auth/*`
- `/api/v1/me`
- `/api/v1/learning-requests`
- `/api/v1/tutors` and `/api/v1/tutees`
- `/api/v1/sessions`
- `/api/v1/account/password`
- `/api/v1/chat/conversations` and `/api/v1/chat/*`
- `/api/v1/resources`
- `/api/v1/feedback` and `/api/v1/support`
- `/api/v1/analytics/*`
- `/api/v1/dashboard`
- `/api/v1/schedule`
- `/api/v1/connect/recommendations`
- `/api/v1/rec-peer-tutor` and `/api/v1/rec-peer-tutee`

Matching recommendations are ranked with the developer-selected algorithm and
returned without creating a connection. The legacy recommendation routes are
compatibility aliases; see [`../server/API.md`](../server/API.md) for the full
contract.

## Install on Linux with systemd

Install from a Release publish on a Linux host with the ASP.NET Core 10 runtime:

```bash
dotnet publish Mentos.Host.csproj -c Release -o publish
sudo ./install.sh
```

On first install, the script creates the `pals` service account, versioned
release directory, `/opt/pals/mentos/current` symlink, and `pals.service`. It
prompts for the private DBSERV base URL and the shared HOST key without echoing
the key. The key must match `HOST_SHARED_KEY` configured for DBSERV. Shared
settings are written to `/opt/pals/mentos/config.yaml` and the root-only
`/etc/pals/mentos.env`; existing settings are preserved on later installs.
Each publish is installed as a new release, and the script checks
`/api/v1/health` after restarting the service.

Production requests are redirected to HTTPS. When TLS terminates at the local
reverse proxy, it must overwrite `X-Forwarded-Proto` with the original client
scheme; Mentos trusts that header only from loopback proxies. Verification and
session cookies remain `Secure`.

Put a TLS/private-network DBSERV origin in the config (for example, a Tailscale
HTTPS name), not an internet-facing plaintext endpoint. To change the shared
URL or key later, update the shared config/environment file and restart with
`sudo systemctl restart pals.service`. The installer will not overwrite a
different existing systemd unit; review that unit before updating it.

## Development login prototype

The student login flow accepts school accounts matching the documented email
policy in every environment. Accounts with an Identity password must enter
their password before completing six-digit email verification. Accounts
without a password verify their email first and can then optionally set a
password or skip setup. DBSERV sends codes through AWS SES; the code is not
printed or returned to the browser. The pending attempt ID stays in an HttpOnly
cookie, and successful verification creates the DBSERV session and records
terms acceptance. Password-only sign-in is not supported.
Student passwords require at least eight characters, including uppercase and
lowercase letters, a number, and a punctuation mark or symbol (spaces do not
count as symbols).

## Recovery

The previous HOST implementation is preserved in
[`bindoc/build/v2-nodeline/mentos.tar.gz`](../bindoc/build/v2-nodeline/mentos.tar.gz).
Its renamed documentation is under
[`bindoc/build/v2-nodeline/builddocs/`](../bindoc/build/v2-nodeline/builddocs/).
