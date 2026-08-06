# TapMood API

ASP.NET Core API for TapMood. This repository is self-contained: its Docker
Compose file starts both the API and PostgreSQL.

## Run with Docker

Requirements: Docker Desktop with Docker Compose.

```powershell
git clone https://github.com/dattk2002/tap-mood-api.git
cd tap-mood-api
Copy-Item env.example env   # optional; edit when integrations are needed
docker compose up --build
```

The defaults work without an `env` file. A local `env` is only needed to
override credentials or configure Google, Gemini, Cloudinary, and other
integrations. Never commit `env`.

### KLIPY GIF metadata

Create an API key in the [KLIPY Partner Panel](https://partner.klipy.com/) and
set `KLIPY__API_KEY` in this API project's `env`. Docker Compose loads that
file into the API container. The Flutter project keeps its own
copy under `TAP_MOOD_KLIPY_API_KEY`; the projects do not share environment
files, and KLIPY does not require a separate client key.

### Chat video uploads

Chat accepts one video per message, optionally with text, up to 5 minutes and
250 MB. New clients create a resumable upload session and send sequential
8 MB chunks with an exact byte offset and SHA-256 checksum. Sessions survive
network interruption for 24 hours; each user may hold at most two active
sessions and 500 MB of active uploads. `Media__VideoUploadChunkMb` can tune the
chunk size between 5 and 10 MB.

After every byte is received, the API queues the existing H.264 720p/30fps
optimization and chunked Cloudinary delivery pipeline. Processing stages are
pushed through `chat.media.job.changed` over SignalR, with the job status
endpoint retained as a 5-second client fallback. The original multipart
endpoint remains available for older clients and non-video attachments.
Long-running jobs renew their processing lease while FFmpeg and Cloudinary are
working.

Kestrel accepts up to 300 MB. If production places a reverse proxy in front of
the API, configure at least the same request limit. For Nginx:

```nginx
client_max_body_size 300m;
proxy_request_buffering off;
```

Also verify any CDN or hosting provider request-size and timeout limits before
enabling 250 MB production uploads.

- API: `http://localhost:5198`
- Swagger: `http://localhost:5198/swagger`
- Health check: `http://localhost:5198/api/health`
- PostgreSQL: `localhost:5432`

Stop the services with `docker compose down`. To also remove the local database
volume, use `docker compose down --volumes`.

## Run without Docker

Start a PostgreSQL 17 instance, copy `env.example` to `env` if your terminal or
IDE loads dotenv files, then provide the required environment variables and run:

```powershell
dotnet restore
dotnet run
```

The local launch profile exposes the API at `http://localhost:5198`.

## Database migrations

The API now uses EF Core migrations. Development defaults to
`Database__MigrationMode=auto`: a database created by the previous
`EnsureCreated`/schema-patch flow is aligned and recorded at the initial
migration without deleting its data. Empty databases receive the full schema
from migrations.

Use strict migration mode in production:

```dotenv
Database__MigrationMode=migrate
```

Create and verify migrations from this directory:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef migrations add DescriptiveName --output-dir Data\Migrations
dotnet tool run dotnet-ef migrations has-pending-model-changes
```

`legacy-patch` remains available only as a temporary rollback aid and is
deprecated.

## Backend tests

The test project uses an isolated in-memory database and does not require
PostgreSQL or external service credentials:

```powershell
dotnet test tests\TapMood.Api.Tests\TapMood.Api.Tests.csproj
```

## Google Sign-In

The API validates Google ID tokens with Google's official .NET auth library.
Signature, issuer, expiry, verified email, and audience are checked before an
account is created or linked. Configure either one audience or all supported
client audiences:

```dotenv
Google__ClientId=your-web-client-id.apps.googleusercontent.com
Google__ClientIds=your-web-client-id.apps.googleusercontent.com;your-ios-client-id.apps.googleusercontent.com;your-android-client-id.apps.googleusercontent.com
```

`Google__ClientSecret` is not sent to Flutter and is not required for ID-token
verification. When no real client ID is configured, `/api/auth/google/config`
reports `configured: false` and the login endpoint returns HTTP 503.

## Sessions and phone OTP

Access tokens default to 15 minutes and rotating refresh sessions default to
30 days. Configure them with `Jwt__AccessTokenMinutes`,
`Jwt__RefreshTokenDays`, and `Jwt__RefreshCookieName`. Refresh tokens are
hashed in the database; replaying an already rotated token revokes its active
session family.

For local testing, `Otp__Provider=development` exposes the code only while the
API runs in Development or Test. Production SMS uses `Otp__Provider=twilio`
with `Twilio__AccountSid`, `Twilio__AuthToken`, and `Twilio__FromNumber`.

## Authorization, safety, and privacy lifecycle

Every new group receives immutable Owner/Admin/Member roles. Custom roles use
resource/action permissions. Group administration, role assignment, kick/ban,
report resolution, and audit-log access are enforced server-side.

Account deletion is recoverable during a configurable grace period and becomes
an automated personal-data purge afterward:

```dotenv
Retention__AccountDeletionGraceDays=30
Retention__AuditLogDays=365
Retention__ResolvedReportDays=365
Retention__RevokedSessionDays=30
Retention__ConsumedOtpHours=24
```

Purged accounts remain only as non-personal tombstones where referential
integrity or audit history requires an identifier.

## Durable chat attachments

Chat images, videos, voice messages, and documents are persisted as durable
PostgreSQL jobs with distributed leases and retry backoff. Voice input is
normalized by FFmpeg to mono M4A/AAC and limited to five minutes. Documents are
limited to 25 MB each and restricted to PDF, Office, TXT, and ZIP formats.
Horizontally scaled API instances must mount the same
`Media__JobStoragePath` read/write volume.

## Main endpoints

- `GET /api/me`
- `GET /api/groups`
- `POST /api/groups`
- `GET /api/groups/{groupId}/home`
- `GET /api/groups/{groupId}/checkins`
- `POST /api/groups/{groupId}/checkins`
- `GET /api/groups/{groupId}/chat/messages`
- `POST /api/groups/{groupId}/chat/messages`
- `GET /api/notifications`
- `GET /api/settings`
- `PUT /api/settings`
