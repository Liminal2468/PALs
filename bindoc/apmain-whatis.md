# What is APMAIN?

APMAIN is the project name for the `dbpals` server. It hosts DBSERV, PALs'
REST API, and the MariaDB database used by the web application. DBSERV handles
application requests and accesses the database on the server side.

The browser connects to Mentos, the HOST application. Mentos forwards
authenticated requests to DBSERV over the configured private, TLS-secured
connection. The browser and Mentos do not connect directly to the database.
See [Mentos setup](maindoc/notes/mentos-whatis.md) for the HOST details.

> [!WARNING]
> Production APIs and databases are private infrastructure. Do not copy production credentials or configuration into a checkout, expose the database directly, or make production changes without authorization.

> [!CAUTION]
> Joining a Tailscale network does not grant access to every service. The owner/admin must authorize the device and ensure the access policy permits it to reach DBSERV. Do not bypass device approval or accept unrelated sharing prompts.

## Connecting to the PALs tailnet

Use these steps only when the project owner has invited you to the existing PALs
tailnet and your work requires access to the private `dbpals` services.

### Windows

1. Download the official [Tailscale for Windows](https://tailscale.com/docs/install/windows) installer (`.exe`) from Tailscale.
2. Run the installer and accept the Windows administrator/UAC prompt for the official Tailscale application.
3. Open the Tailscale icon from the system tray and select **Log in**.
4. Sign in using the account invited to the existing PALs tailnet. Confirm that this is the intended tailnet; do not create a new one.

### Linux

For supported Linux distributions, follow the [official Tailscale Linux installation guide](https://tailscale.com/docs/install/linux). The official install script and `tailscale up` require appropriate administrator privileges:

```bash
curl -fsSL https://tailscale.com/install.sh | sh
sudo tailscale up
```

`tailscale up` prints a sign-in URL. Open it in a browser and authenticate
with the account invited to the existing PALs tailnet.

After signing in, check the Tailscale tray status on Windows or run
`tailscale status` on Linux. Tailnet membership alone does not configure
application credentials, authorize every service, enable Funnel, or publish the
Mentos API.

References: [Tailscale quickstart](https://tailscale.com/docs/how-to/quickstart),
[Windows installation](https://tailscale.com/docs/install/windows),
[Linux installation](https://tailscale.com/docs/install/linux), and
[access control](https://tailscale.com/docs/features/access-control).

