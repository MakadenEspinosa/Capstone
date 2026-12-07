# E-S Events

E-S Events is a capstone project for account management and event coordination. It includes a calendar for creating and managing events and exporting visible event data.

## Current functionality

- Register an account with an email address, name, and password.
- Sign in and out using cookie-based authentication.
- View and update your own profile, or permanently delete your account.
- Browse active members of your company; administrators can manage user details and department assignments.
- Access user-management endpoints protected by authentication and authorization.
- View and manage calendar events and export visible events to Word or Excel.
- Persist application and identity data in PostgreSQL.

Newly registered accounts receive the standard `User` role. Administrator-only features are implemented, but the project does not currently include an administrator bootstrap or role-management workflow.

### Web pages

| Page | Access |
| --- | --- |
| `/ui/login` (also `/`) | Public |
| `/ui/register` | Public |
| `/ui/user` | Signed-in users |
| `/ui/users` | Signed-in company members; administrators can manage members |
| `/ui/calendar` | Signed-in users |

### HTTP API

| Method | Route | Access |
| --- | --- | --- |
| `GET` | `/api/auth/csrf` | Public; obtains an antiforgery token |
| `POST` | `/api/auth/login` | Public |
| `POST` | `/api/auth/logout` | Signed-in users |
| `GET` | `/api/auth/session` | Signed-in users |
| `POST` | `/api/users` | Public registration |
| `GET` | `/api/users` | Administrators |
| `GET` | `/api/users/directory` | Active members of the caller's company; contact details and company roles only |
| `GET` | `/api/users/{id}` | Account owner or administrator |
| `PUT` | `/api/users/{id}` | Account owner or administrator |
| `DELETE` | `/api/users/{id}` | Account owner or administrator |
| `GET` | `/api/events/export/{format}` | Signed-in users; visible events only |

State-changing requests must include a valid antiforgery token. For API clients, first call `GET /api/auth/csrf`, retain the antiforgery cookie, and send the returned `RequestToken` in the `X-CSRF-TOKEN` header on `POST`, `PUT`, and `DELETE` requests.

The OpenAPI document is available at `/openapi/v1.json` in the Development environment.

## Technology

- .NET 10 / ASP.NET Core
- Blazor Interactive Server and MudBlazor
- ASP.NET Core Identity
- Entity Framework Core with PostgreSQL
- Docker Compose and NGINX for containerized deployment
- xUnit for domain tests

## Export calendar events

On the calendar page, select **Export** to download the displayed calendar dates as
Word (`.docx`) or Excel (`.xlsx`). You can change the inclusive start and end dates
and optionally include participants and their event roles. Exports include only
events visible to your account, including events that overlap the selected range.
Participant details are included only for events you organize or administer,
matching the calendar's event-details view.
Dates and times are shown in your browser's time zone, which is labeled in the
report. Excel dates are stored as date/time values for sorting and filtering.

## Company management and data isolation

The Company page moves company setup out of chat. An unassigned user can create
a company (becoming its owner) or join with a company code. Company administrators
can add an active unassigned user by exact email and generate member codes. Only
the owner can generate administrator codes, change administrator roles, or
transfer ownership to another administrator. Generating a code invalidates its
previous value; codes are shown only once and stored as hashes. Transferring
ownership invalidates the administrator code.

**Do not use the current deployment for confidential data from separate
companies until the updated application and migrations have been deployed and
verified.** The application code scopes event, department, user-directory,
export, chat, and notification access to company membership. Company-member
removal transfers sole-organizer events to a selected active participant,
removes the member from departments, cancels pending notifications, and revokes
live chat access. A member must be removed from the company before their
account can be suspended or deleted; ownership must be transferred before
removing the owner.

The isolation migration adds nullable company references to events and
departments without assigning existing records. Unassigned events and
departments are hidden from ordinary company views and must be assigned through
the platform-administrator recovery endpoints after their participants or
members belong to the selected company. No legacy records are automatically
assigned or deleted.

Event notifications retain their company and recipient account and are canceled
if the recipient is no longer an active member when delivery is attempted. The
notification migration cancels existing unsent notifications that lack this
information, preserving their records and message contents; sent and
previously failed messages are unchanged. Stop older application instances and
the mail worker before deploying these migrations. PostgreSQL migrations run
automatically when the web application starts.

Chat connection and circuit revocation currently use in-process registries.
The supplied Compose deployment runs one web application instance; do not
scale it horizontally without adding and validating distributed SignalR
messaging and access revocation.

In a one-to-one chat, the conversation menu can close the conversation for the
current user without deleting messages. A new message or starting the chat
again reopens it; history remains subject to the 30-day message retention.
Mute is a saved per-user preference for future chat alerts. Chat currently has
no push or sound alerts, so mute does not suppress messages or unread badges.

Users can report a conversation by selecting up to 50 available messages and
providing a description. Company owners and administrators can review reports
in Chat, except that a reported administrator cannot view or resolve a report
about themselves. There is no email notification; if no eligible administrator
exists, the report waits for one. The selected excerpts are copied to PostgreSQL
and remain available until an eligible administrator resolves and deletes the
report, even after the original chat messages expire. Database backups may retain
deleted reports until those backups expire.

Choose **Group chats** in Chat to create and manage groups, read history, send
messages, and report a participant. The **Direct chats** toggle returns to
one-to-one conversations. Groups start with three to five
participants from the same company. Any group member can rename the group, add
members up to the five-person limit, remove members, or leave. Membership changes
are serialized in PostgreSQL to enforce the limit under concurrent requests.
Mute and close preferences are personal. Leaving or removal revokes group access;
removal from the company also removes group memberships, so joining the company
again does not automatically restore access. A group becomes permanently closed
when its final participant leaves.

### Chat image sharing

Use **Share image** in a direct or group conversation to select one JPG/JPEG,
PNG, or WebP image (maximum 5 MiB). **Send image** sends it as its own message;
text can be sent separately. Upload progress, in-chat previews, downloads, and
explicit error/retry controls are available. GIF, SVG, disk images (`.img`),
documents, archives, and video uploads are not accepted.

The server decodes and validates the contents, rejects animation, limits input
dimensions to 4096 pixels per side and 16 megapixels, and generates a fresh WebP
at most 1600 pixels per side. Original bytes and metadata are not stored.
Attachment bytes are outside the public web root. Downloads require an active
company membership and current conversation access, plus a saved, unexpired
message. Removed group members lose download access; re-added members regain
access to available history. Already downloaded copies cannot be revoked.
Reports retain the text excerpt "Shared image", not the image bytes.

PostgreSQL stores attachment ownership, conversation target, expiry, and the
stable message ID. Group images use the existing durable outbox. Direct image
retries reuse the same Cassandra key and original timestamp, but the direct
path does not have a durable notification outbox. Upload/send IDs and file
names for uncertain image sends are kept in tab `sessionStorage` before sending.
Reload supports retrying an uploaded image without selecting its bytes again.
Dismiss only clears local retry state; it does not undo an accepted send.
Logout does not clear this tab storage, so clear it on shared devices.

Sent images expire with their message after 30 days. Unsent/interrupted uploads
expire after one hour. A worker checks every five minutes and retries failed
object deletion without dropping its PostgreSQL cleanup record. Expired images
are denied immediately even if physical cleanup is delayed. Backups and S3
object versions can retain deleted bytes beyond this period.

`ChatAttachments:Provider` defaults to `Local`. The supplied Compose files mount
a private persistent volume at `/var/chat-attachments`; no new AWS service is
required for this proof of concept. This increases EC2 disk usage, so monitor
free space. For S3, set `CHAT_ATTACHMENTS_PROVIDER=S3` and
`CHAT_ATTACHMENTS_S3_BUCKET` in the production environment. The bucket must be
private; the EC2 role needs `s3:PutObject`, `s3:GetObject`, and `s3:DeleteObject`
on its `chat-attachments/*` prefix. Existing profile-image-only permissions do
not grant that access. Approve any IAM/bucket changes separately before enabling
S3. Stored objects use AES256 encryption; no public URLs or ACLs are created.
S3 storage, requests, downloads, and retained versions can incur charges.
The 5 MiB per-image limit is not a total user/company storage quota.

### Chat voice clips

Use **Record voice clip** in a direct or group conversation, allow microphone
access, then stop and preview the recording before sending it. Recordings stop
automatically before 60 seconds and must be at most 2 MiB. A secure context
(HTTPS or localhost) and a browser with microphone and MediaRecorder support
are required. The recorder accepts browser-generated WebM/Opus or MP4 audio;
the server validates and converts it to MP3 for playback.
Arbitrary audio-file uploads are not included.
Leaving a conversation while recording cancels the recording and stops its
microphone track.

Voice clips use the same private attachment storage, current-access checks,
30-day retention, cleanup, and stable send retries as chat images. Only the
text "Voice message", not audio, is retained in reports. Uploaded sends awaiting
confirmation keep their IDs in tab `sessionStorage`; an unsent recording itself
is lost on reload. Dismissing a retry does not cancel an accepted message.

FFmpeg must be available on the server's `PATH`; the Docker image installs it.
For local runs outside Docker, install FFmpeg separately, including its MP3
encoder. The voice-processing tests also require FFmpeg. Like image attachments,
the per-clip limit is not an aggregate storage quota.

### One-to-one calls

Use the phone or video button in a direct conversation. Incoming calls appear
while the signed-in application is open, including outside chat. Accept or
decline the invitation; an unanswered call expires after 45 seconds. The first
device to accept takes the call. Controls include mute, camera off for video
calls, and hang up. Calls require microphone/camera permission and HTTPS or
localhost. They do not ring when the browser is closed, and group calls are not
supported. Calls are not recorded or stored by the application.

Media is exchanged using WebRTC. Peers and any configured ICE servers can see
network addresses. By default no external STUN or TURN server is configured:
calls may work on a local network but fail across NATs or restrictive networks.
Configure `Calls:IceServers` using ASP.NET Core configuration, for example:

```json
{
  "Calls": {
    "IceServers": [
      { "Urls": ["stun:your-stun-host:3478"] },
      { "Urls": ["turns:your-turn-host:5349"], "Username": "temporary-user", "Credential": "temporary-password" }
    ]
  }
}
```

ICE server credentials are sent to signed-in browsers and must not be treated
as secrets. The optional self-hosted TURN overlay issues short-lived credentials
for each call without exposing its shared secret. See the [deployment
runbook](DEPLOY.md#optional-self-hosted-turn-relay) for configuration, costs,
networking, and limitations. The overlay is not enabled by default. Call
coordination is in memory on a single application instance; restarts and
circuit disconnects end calls. Multiple instances need shared coordination
before calling can be scaled out.

### Group chat interface and delivery

Group creation has a separate name card and a searchable company-member dropdown.
Selected members appear as removable chips; the picker excludes those already
selected and stops at four other people. Group chat surfaces adapt to light/dark
mode and are separated from the page by a bordered conversation panel.

The group menu supports renaming, adding/removing members, leaving, personal mute,
and personal close. **Show closed groups** makes personal closed groups available
to reopen without deleting history. Group reports require a description and 1 to
50 explicitly selected available messages from any sender, not just the reported
participant. Reports save group-name and excerpt-sender snapshots; the same
company-admin review and reported-user exclusion rules apply.

Group messages use a separate company/group Cassandra partition with 30-day
retention. New and re-added members can read all available history. New messages
reopen personal closed chats without changing mute preferences. History uses a
timestamp/message-ID cursor; read watermarks never move backwards, and unread
counts exclude the current user's messages and expired rows. Live delivery uses
distinct group events in SignalR and the Blazor circuit registry, addressed only
to current active participants. Membership is rechecked under locks after message
metadata commits, so members removed before dispatch do not receive the message.

Group sends first commit a durable PostgreSQL outbox entry and reserved timestamp.
Callers must generate a message ID once and reuse that ID and content when retrying
an uncertain send. Within the 30-day receipt window, repeated requests return the
existing send rather than creating a duplicate; reusing an ID for different
content or another sender is rejected. Send responses and the sender-only status
lookup distinguish `Pending`, `Saved`, and `Failed`, with a separate flag for
pending live notification. `Saved` means history persistence and its PostgreSQL
metadata have committed, not that every device has displayed the message.

The group interface saves message text and its stable retry ID in tab-scoped
`sessionStorage` before submitting. Reloading restores unconfirmed sends with
**Retry same send** controls; status polling removes confirmed saved drafts.
Normal sends do not show a queued-message toast; pending status stays inline,
and send/storage errors still produce explicit alerts.
**Dismiss saved send** removes only that browser draft, not a server-accepted
message. Failed or expired drafts remain visible for explicit dismissal.
Logging out does not clear saved draft text; clear tab storage on shared devices.
Clearing storage or changing devices removes local retry controls, not accepted
server work. Browser-storage failures visibly disable sending or retain the
existing retry identity rather than submitting a new copy.

The background worker waits two seconds when idle and drains due batches without
that delay while work remains. It retries storage and notification
failures with exponential backoff capped at five minutes. Pending sends survive app
restarts. Persistence is ordered within each group so a failed earlier write cannot
be skipped by a later read watermark; failed live notifications do not block later
history writes. A Cassandra success followed by a PostgreSQL rollback is repaired
using the same message ID and timestamp. Notification retries do not rewrite saved
history and recheck current membership each time. A group closing before storage,
or the original 30-day retention deadline expiring, cancels the pending send with
an explicit failure status. Retries never renew that retention deadline.

Completed outbox payloads are cleared; minimal idempotency receipts are removed
after 30 days. Pending payloads are cleared when they expire or are canceled.
Database backups may retain cleared payloads until those backups expire.
Notifications are at-least-once: the circuit registry suppresses the last 2,000
successfully delivered group-message IDs per subscription. The group interface
merges history/live updates by message ID and refreshes every five seconds to
recover missed updates; external SignalR clients must also merge by message ID,
including after reconnecting. Offline users read saved history when reconnecting;
there is no device-level acknowledgement guarantee. These changes apply to group
messages, not the existing one-to-one send path.

The databases still do not share an atomic distributed transaction; the outbox
provides recoverable eventual consistency instead. The Blazor registry remains
process-local, so multiple app instances would require distributed circuit
delivery/revocation. No new AWS service is needed for this single-instance worker.

For isolated local testing, `docker compose -f docker-compose.isolation-test.yml
up -d --build` starts a separate application at `http://localhost:18080`, with
its own PostgreSQL, Cassandra, and mail catcher. It uses separate Docker volumes
and does not replace the normal deployment. The database password in this
configuration is only for local disposable test data; do not use this setup
for real company data. Stop it with `docker compose -f
docker-compose.isolation-test.yml stop`; stopping preserves its test data.

The department-name migration changes the database index and is applied at
application startup. Rolling it back can fail if different companies have
created departments with the same name; resolve such duplicates first.

The onboarding migration enforces one company per account. If existing users
belong to multiple companies, migration stops without choosing or removing any
membership; resolve those memberships manually before restarting. Existing
companies are not automatically assigned an owner. A platform administrator can
use `POST /api/companies/{companyId}/recover-owner` with `{"userId":"..."}` to
assign an active existing member as the owner of an ownerless company. The
request requires authentication and an antiforgery token.

## Profile image storage

Profile images are limited to 5 MiB and accepted as JPEG, PNG, or WebP. Images
are served through the authenticated application, not public S3 URLs. Local
development uses in-memory storage by default, so locally uploaded images are
lost when the application restarts.

For production, create a private S3 bucket in the application's AWS region with
S3 Block Public Access enabled. Configure `.env.production` with
`PROFILE_IMAGES_S3_BUCKET` and `AWS_REGION` as shown in
`.env.production.example`. The production Compose file selects S3 and the
application uses the EC2 instance profile; do not put AWS access keys in the
environment file.

Attach an instance role policy scoped to the image objects (replace the bucket
name):

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": ["s3:PutObject", "s3:GetObject", "s3:DeleteObject"],
      "Resource": "arn:aws:s3:::YOUR_PROFILE_IMAGES_BUCKET/profile-images/*"
    }
  ]
}
```

The application requests server-side AES256 encryption for uploads. Because
the application runs in Docker on EC2, ensure the instance's IMDSv2 response
hop limit permits containers to retrieve instance-profile credentials. No
public bucket access or `s3:ListBucket` permission is required.

## Repository structure

```text
src/
  ESEvents.Domain/         Domain entities, value objects, and rules
  ESEvents.Application/    User services and application contracts
  ESEvents.Infrastructure/ Identity, persistence, and migrations
  ESEvents.Web/            Blazor UI and HTTP API
tests/
  ESEvents.Domain.Tests/   Domain unit tests
```

## Run with Docker Compose

Requirements: Docker Desktop (or Docker Engine) with the Compose plugin, plus the .NET 10 SDK and `dotnet-ef` for applying the database migrations.

1. Create a `.env` file in the repository root. This file is ignored by Git.

   ```dotenv
   POSTGRES_USER=postgres
   POSTGRES_PASSWORD=replace-with-a-local-password
   POSTGRES_DB=esevents
   ```

2. Start PostgreSQL and apply the database migrations before starting the application:

   ```powershell
   docker compose up -d postgresql
   ```

   Follow steps 3–5 in [Run locally](#run-locally) to set the connection string and run `dotnet ef database update`.

3. Start the application stack:

   ```powershell
   docker compose up --build
   ```

4. Open [http://localhost:8080](http://localhost:8080).

Compose runs PostgreSQL, the web application, and an NGINX reverse proxy. PostgreSQL is published on `localhost:5433`; the application is exposed through NGINX on `localhost:8080`. PostgreSQL data and ASP.NET Core data-protection keys are stored in named Docker volumes. Entity Framework Core migrations are not automatically applied at startup.

## Run locally

Requirements: .NET 10 SDK and Docker Compose (for the PostgreSQL service).

1. Create the `.env` file described above.
2. Start PostgreSQL:

   ```powershell
   docker compose up -d postgresql
   ```

3. Set the connection string for the web project in PowerShell. Enter the same password used in `.env` when prompted:

   ```powershell
   $dbPassword = Read-Host "PostgreSQL password"
   $connectionString = "Host=localhost;Port=5433;Database=esevents;Username=postgres"
   $connectionString += ";Pass" + "word=$dbPassword"
   $env:ConnectionStrings__Default = $connectionString
   ```

4. If you do not already have the Entity Framework CLI, install it:

   ```powershell
   dotnet tool install --global dotnet-ef --version 10.0.13
   ```

5. Apply the database migrations:

   ```powershell
   dotnet ef database update --project src/ESEvents.Infrastructure --startup-project src/ESEvents.Web
   ```

6. Run the web application:

   ```powershell
   dotnet run --project src/ESEvents.Web
   ```

Use the local URL printed by `dotnet run`. The connection string must be set in the same shell before running the migration and application commands.

## Tests

Run the solution's tests with:

```powershell
dotnet test ESEvents.sln
```

The current test project covers domain behavior; web and API integration tests are not included yet.

## Project status

This is a work in progress with user-account, event-management, and calendar-export functionality.
