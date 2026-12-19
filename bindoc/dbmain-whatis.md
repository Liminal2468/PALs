# DBMAIN

DBMAIN, otherwise known as DBSERV, is a separate server application. It provides the private backend and data-service API used by the WebApp, while MENTOS remains the browser-facing HOST and API boundary. This separation improves security by ensuring that browser clients communicate with MENTOS, which then communicates with DBSERV for backend operations and credentials.

## Overview

The API consists of at least 188 documented endpoint operations, each used for a specific application, authentication, administration, communication, resource, support, analytics, or database-service function. 

> [!NOTE]
> This count includes the public-facing `/api/v1` routes, the private `/internal/v1` routes used by MENTOS, and the protected `/dev` routes used by the administrative interface.

Here is the comprehensive list of the documented endpoints:

### Public

| Scope | Method | Endpoint | Purpose |
|---|---|---|---|
| Public | GET | `/api/v1/health` | Checks service liveness. |
| Public | GET | `/api/v1/frontend/status` | Returns HOST status. |
| Public | GET | `/api/v1/auth/options` | Returns login and terms options. |
| Public | POST | `/api/v1/auth/login` | Starts student authentication. |
| Public | POST | `/api/v1/verify` | Verifies the email code and creates a session. |
| Public | POST | `/api/v1/auth/resend` | Resends an email verification code. |
| Public | POST | `/api/v1/auth/password` | Sets a student's password. |
| Public | POST | `/api/v1/auth/password/login` | Verifies a password and starts code verification. |
| Public | POST | `/api/v1/account/password` | Changes the signed-in learner's password. |
| Public | POST | `/api/v1/auth/password/reset` | Sends a password-reset link. |
| Public | POST | `/api/v1/auth/password/reset/confirm` | Consumes a reset link and changes the password. |
| Public | POST | `/api/v1/auth/admin/login` | Starts administrator/developer authentication. |
| Public | GET | `/api/v1/session` | Returns the current session account. |
| Public | POST | `/api/v1/auth/logout` | Revokes the current session. |
| Public | DELETE | `/api/v1/session` | Logout alias. |
| Public | GET | `/api/app/updates` | Returns Android update metadata or a signed APK. |
| Public | GET | `/api/v1/me` | Reads the current profile. |
| Public | PATCH | `/api/v1/me` | Updates the current profile. |
| Public | GET | `/api/v1/users` | Lists safe user summaries for privileged users. |
| Public | PATCH | `/api/v1/users/{id}` | Updates a user's status or learning roles. |
| Public | GET | `/api/v1/pages` | Lists role-filtered page metadata. |
| Public | PATCH | `/api/v1/pages/{id}` | Updates allowlisted page metadata. |
| Public | GET | `/api/v1/tutors` | Lists active tutors and subjects. |
| Public | GET | `/api/v1/tutees` | Lists open learning requests. |
| Public | GET | `/api/v1/learning-requests` | Lists the current user's requests. |
| Public | POST | `/api/v1/learning-requests` | Creates a learning request. |
| Public | DELETE | `/api/v1/learning-requests/{id}` | Deletes an eligible open request. |
| Public | POST | `/api/v1/learning-requests/{id}/disposition` | Archives, reopens, or hides a request. |
| Public | GET | `/api/v1/connect/recommendations` | Returns ranked peer recommendations. |
| Public | POST | `/api/v1/connect` | Claims a match and creates a pending session. |
| Public | GET | `/api/v1/rec-peer-tutor` | Tutor recommendation compatibility alias. |
| Public | GET | `/api/v1/rec-peer-tutee` | Tutee recommendation compatibility alias. |
| Public | GET | `/api/v1/recommended-peer-tutors` | Legacy tutor recommendation alias. |
| Public | GET | `/api/v1/tutors/recommended` | Legacy tutor recommendation alias. |
| Public | GET | `/api/v1/tutees/recommended` | Legacy tutee recommendation alias. |
| Public | GET | `/api/v1/sessions` | Lists visible sessions. |
| Public | POST | `/api/v1/sessions` | Creates a connection/session alias. |
| Public | PATCH | `/api/v1/sessions/{id}` | Changes a session status. |
| Public | PATCH | `/api/v1/sessions/{id}/schedule` | Reschedules a session. |
| Public | GET | `/api/v1/notifications` | Lists notifications and unread count. |
| Public | PATCH | `/api/v1/notifications/{id}/read` | Marks a notification as read. |
| Public | GET | `/api/v1/chat/conversations` | Lists the user's conversations. |
| Public | GET | `/api/v1/chat/students` | Searches active students for tutoring. |
| Public | POST | `/api/v1/chat/direct-conversations` | Starts or reuses a direct conversation. |
| Public | GET | `/api/v1/chat/conversations/{id}/messages` | Reads conversation messages. |
| Public | DELETE | `/api/v1/chat/messages/{messageId}` | Hides a message from the current user. |
| Public | GET | `/api/v1/users/{id}/profile` | Reads a safe peer profile. |
| Public | GET | `/api/v1/chat/announcements` | Lists learner-visible announcements. |
| Public | GET | `/api/v1/maintenance/notices` | Lists active maintenance notices. |
| Public | POST | `/api/v1/chat/conversations/{id}/messages` | Sends a moderated chat message. |
| Public | POST | `/api/v1/chat/messages/{messageId}/reaction` | Toggles a message reaction. |
| Public | POST | `/api/v1/reports` | Reports a user or conversation. |
| Public | GET | `/api/v1/dashboard` | Returns dashboard aggregates. |
| Public | GET | `/api/v1/schedule` | Lists active calendar events. |
| Public | POST | `/api/v1/schedule` | Creates a calendar event. |
| Public | PATCH | `/api/v1/schedule/{id}` | Updates a calendar event. |
| Public | DELETE | `/api/v1/schedule/{id}` | Deactivates a calendar event. |
| Public | GET | `/api/v1/resources` | Lists accessible resources. |
| Public | POST | `/api/v1/resources` | Creates a link resource. |
| Public | POST | `/api/v1/resources/upload` | Uploads a resource file. |
| Public | PATCH | `/api/v1/resources/{id}` | Updates an owned resource. |
| Public | PATCH | `/api/v1/resources/{id}/status` | Changes resource lifecycle status. |
| Public | DELETE | `/api/v1/resources/{id}` | Deletes an owned resource. |
| Public | GET | `/api/v1/resources/{id}/file` | Downloads an accessible resource file. |
| Public | PATCH | `/api/v1/resources/{id}/moderation` | Moderates a resource. |
| Public | GET | `/api/v1/feedback` | Lists feedback and vote counts. |
| Public | POST | `/api/v1/feedback` | Creates feedback. |
| Public | POST | `/api/v1/feedback/{id}/votes` | Records an up-vote. |
| Public | POST | `/api/v1/feedback/{id}/votes/down` | Records a down-vote. |
| Public | POST | `/api/v1/support` | Creates a support ticket. |
| Public | POST | `/api/v1/analytics/events` | Records a consent-gated analytics event. |
| Public | GET | `/api/v1/analytics/consent` | Reads analytics consent status. |
| Public | POST | `/api/v1/analytics/consent` | Grants or withdraws analytics consent. |
| Public | GET | `/api/v1/analytics/summary` | Returns the user's analytics summary. |

### Internals

| Scope | Method | Endpoint | Purpose |
|---|---|---|---|
| Internal | POST | `/internal/v1/accounts/provision` | Provisions a recognized school account. |
| Internal | POST | `/internal/v1/auth/login` | Validates login and sends a code. |
| Internal | POST | `/internal/v1/auth/resend` | Sends another verification code. |
| Internal | POST | `/internal/v1/auth/verify` | Verifies a code and creates a session. |
| Internal | POST | `/internal/v1/auth/password` | Sets an optional password. |
| Internal | POST | `/internal/v1/account/password` | Changes the learner password. |
| Internal | POST | `/internal/v1/auth/password/login` | Verifies a learner password. |
| Internal | POST | `/internal/v1/auth/admin/login` | Authenticates a privileged account. |
| Internal | GET | `/internal/v1/auth/session` | Resolves a HOST session. |
| Internal | DELETE | `/internal/v1/auth/session` | Revokes a HOST session. |
| Internal | GET | `/internal/v1/me` | Reads the current account. |
| Internal | PATCH | `/internal/v1/me` | Updates the current account. |
| Internal | GET | `/internal/v1/dashboard` | Returns dashboard aggregates. |
| Internal | GET | `/internal/v1/connect/recommendations` | Returns ranked peer matches. |
| Internal | POST | `/internal/v1/connect` | Creates a match and session. |
| Internal | GET | `/internal/v1/users` | Lists privileged user summaries. |
| Internal | PATCH | `/internal/v1/users/{id}` | Changes status or learning roles. |
| Internal | GET | `/internal/v1/pages` | Lists safe page metadata. |
| Internal | PATCH | `/internal/v1/pages/{id}` | Updates page metadata. |
| Internal | GET | `/internal/v1/tutors` | Lists active tutors. |
| Internal | GET | `/internal/v1/tutees` | Lists open tutee requests. |
| Internal | GET | `/internal/v1/learning-requests` | Lists learning requests. |
| Internal | POST | `/internal/v1/learning-requests` | Creates a learning request. |
| Internal | POST | `/internal/v1/learning-requests/{id}/disposition` | Changes request disposition. |
| Internal | GET | `/internal/v1/sessions` | Lists sessions. |
| Internal | POST | `/internal/v1/sessions` | Creates a session. |
| Internal | PATCH | `/internal/v1/sessions/{id}` | Updates a session. |
| Internal | PATCH | `/internal/v1/sessions/{id}/schedule` | Reschedules a session. |
| Internal | GET | `/internal/v1/notifications` | Lists notifications. |
| Internal | PATCH | `/internal/v1/notifications/{id}/read` | Marks a notification as read. |
| Internal | GET | `/internal/v1/chat/conversations` | Lists conversations. |
| Internal | GET | `/internal/v1/chat/students` | Searches students. |
| Internal | POST | `/internal/v1/chat/direct-conversations` | Starts a direct conversation. |
| Internal | GET | `/internal/v1/chat/conversations/{id}/messages` | Reads messages. |
| Internal | DELETE | `/internal/v1/chat/messages/{messageId}` | Hides a message. |
| Internal | GET | `/internal/v1/users/{id}/profile` | Reads a peer profile. |
| Internal | GET | `/internal/v1/chat/announcements` | Lists announcements. |
| Internal | GET | `/internal/v1/maintenance/notices` | Lists maintenance notices. |
| Internal | POST | `/internal/v1/chat/conversations/{id}/messages` | Persists a moderated message. |
| Internal | POST | `/internal/v1/chat/messages/{messageId}/reaction` | Toggles a reaction. |
| Internal | POST | `/internal/v1/reports` | Stores a user report. |
| Internal | GET | `/internal/v1/analytics/consent` | Reads consent status. |
| Internal | POST | `/internal/v1/analytics/consent` | Updates consent status. |
| Internal | POST | `/internal/v1/analytics/events` | Records an analytics event. |
| Internal | GET | `/internal/v1/analytics/summary` | Returns an analytics summary. |
| Internal | GET | `/internal/v1/schedule` | Lists calendar events. |
| Internal | POST | `/internal/v1/schedule` | Creates a calendar event. |
| Internal | PATCH | `/internal/v1/schedule/{id}` | Updates a calendar event. |
| Internal | DELETE | `/internal/v1/schedule/{id}` | Deactivates a calendar event. |
| Internal | GET | `/internal/v1/resources` | Lists resources. |
| Internal | POST | `/internal/v1/resources` | Creates a resource. |
| Internal | PATCH | `/internal/v1/resources/{id}` | Updates a resource. |
| Internal | DELETE | `/internal/v1/resources/{id}` | Deletes a resource. |
| Internal | POST | `/internal/v1/resources/upload` | Uploads a resource file. |
| Internal | GET | `/internal/v1/resources/{id}/file` | Streams a resource file. |
| Internal | PATCH | `/internal/v1/resources/{id}/status` | Changes resource lifecycle. |
| Internal | PATCH | `/internal/v1/resources/{id}/moderation` | Moderates a resource. |
| Internal | GET | `/internal/v1/feedback` | Lists feedback. |
| Internal | POST | `/internal/v1/feedback` | Creates feedback. |
| Internal | POST | `/internal/v1/feedback/{id}/votes` | Records an up-vote. |
| Internal | POST | `/internal/v1/feedback/{id}/votes/down` | Records a down-vote. |
| Internal | GET | `/internal/v1/support/agents` | Lists eligible support staff. |
| Internal | GET | `/internal/v1/support/tickets` | Lists learner tickets. |
| Internal | GET | `/internal/v1/support/tickets/{id}` | Reads a ticket thread. |
| Internal | POST | `/internal/v1/support` | Creates a support ticket. |
| Internal | POST | `/internal/v1/support/tickets/{id}/messages` | Adds a ticket message. |

### Developer

| Scope | Method | Endpoint | Purpose |
|---|---|---|---|
| Developer | POST | `/dev/login` | Starts developer login. |
| Developer | POST | `/dev/mfa/verify` | Verifies developer MFA. |
| Developer | GET | `/dev/session` | Reads the developer session. |
| Developer | POST | `/dev/logout` | Signs out the developer. |
| Developer | GET | `/dev/profile` | Reads the developer profile. |
| Developer | GET | `/dev/users` | Lists student accounts. |
| Developer | GET | `/dev/users/{id}/profile` | Reads a reported-user profile. |
| Developer | GET | `/dev/users/{id}/management-profile` | Reads account management details. |
| Developer | PATCH | `/dev/users/{id}/roles` | Changes learning roles. |
| Developer | POST | `/dev/users/{id}/email` | Emails a student. |
| Developer | POST | `/dev/users/{id}/deletion/challenge` | Creates a deletion challenge. |
| Developer | POST | `/dev/users/{id}/deletion/confirm` | Confirms account deletion. |
| Developer | POST | `/dev/users/{id}/deletion/cancel` | Cancels a deletion challenge. |
| Developer | POST | `/dev/users/{id}/restore` | Restores an account. |
| Developer | PATCH | `/dev/users/{id}/status` | Suspends or reinstates an account. |
| Developer | POST | `/dev/users/{id}/chat-mute` | Applies a chat mute. |
| Developer | DELETE | `/dev/users/{id}/chat-mute` | Removes a chat mute. |
| Developer | GET | `/dev/database` | Returns database health and table inventory. |
| Developer | GET | `/dev/database/tables/{tableName}` | Reads a paginated table view. |
| Developer | GET | `/dev/requests` | Lists learning requests. |
| Developer | GET | `/dev/notifications` | Lists administrator notifications. |
| Developer | PATCH | `/dev/notifications/{id}/read` | Marks an administrator notification as read. |
| Developer | GET | `/dev/reports` | Lists submitted reports. |
| Developer | POST | `/dev/reports/{id}/check` | Reviews a report. |
| Developer | GET | `/dev/resources` | Lists resources for administration. |
| Developer | POST | `/dev/resources` | Creates an administrator-owned resource. |
| Developer | POST | `/dev/resources/upload` | Uploads an administrator resource. |
| Developer | PATCH | `/dev/resources/{id}` | Edits a resource. |
| Developer | PATCH | `/dev/resources/{id}/status` | Changes resource lifecycle. |
| Developer | DELETE | `/dev/resources/{id}` | Deletes a resource. |
| Developer | GET | `/dev/resources/{id}/file` | Downloads a resource file. |
| Developer | GET | `/dev/chat/moderation/logs` | Lists message metadata. |
| Developer | GET | `/dev/chat/moderation/calls` | Lists chat request metadata. |
| Developer | GET | `/dev/chat/moderation/violations` | Lists moderation violations. |
| Developer | GET | `/dev/chat/announcements` | Lists announcements. |
| Developer | POST | `/dev/chat/announcements` | Publishes an announcement. |
| Developer | GET | `/dev/chat/maintenance` | Lists maintenance notices. |
| Developer | GET | `/dev/chat/maintenance/{id}` | Reads a maintenance notice. |
| Developer | POST | `/dev/chat/maintenance` | Publishes a maintenance notice. |
| Developer | GET | `/dev/support/tickets` | Lists learner tickets for administrators. |
| Developer | GET | `/dev/support/tickets/{id}` | Reads a support ticket thread. |
| Developer | POST | `/dev/support/tickets/{id}/messages` | Replies to a support ticket. |
| Developer | GET | `/dev/mfa` | Reads MFA status. |
| Developer | POST | `/dev/mfa/setup` | Creates MFA setup data. |
| Developer | POST | `/dev/mfa/confirm` | Enables MFA and returns recovery codes. |
| Developer | POST | `/dev/mfa/disable` | Disables MFA after re-authentication. |
| Developer | GET | `/dev/system/matching-algorithms` | Lists matching algorithms. |
| Developer | PUT | `/dev/system/matching-algorithms/active` | Selects the active matching algorithm. |

These endpoints are provisioned by DBSERV and accessed through MENTOS according to their route scope, authentication, authorization, and data-access rules.

For the complete current route and schema reference, see [PALs API documentation](../server/API.md).