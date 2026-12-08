# PALs frontend pages

These HTML fragments are loaded into the main page's `.content` element by
`JS/pals.js`.

`messages.html` and `JS/messages.js` remain a standalone design prototype and
reference. They are not the live Mentos implementation and their demo messages
are not delivered to another user.

The live Messages page is in `mentos/Views/Pals/Partials/messages.cshtml` and
uses `mentos/public/scripts/messages.js` with the authenticated
`/api/v1/chat/conversations` routes. DBSERV persists member-only messages in the
`messages` table and links conversations to study sessions.
