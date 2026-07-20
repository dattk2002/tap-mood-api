# TapMood API

ASP.NET Core Minimal API for TapMood. The API now uses EF Core with PostgreSQL and seeds starter data on an empty database.

## Requirements

- .NET SDK 10.0 or newer
- PostgreSQL 17 or newer

## Run locally

Create the database first, then run:

```powershell
cd tap_mood_api
dotnet restore
dotnet run
```

Swagger:

```text
http://localhost:5198/swagger
```

Health check:

```text
GET http://localhost:5198/api/health
```

Database setup and Docker steps are documented in `../DEPLOYMENT.md`.

## Main endpoints

- `GET /api/me`
- `GET /api/groups`
- `GET /api/groups/{groupId}`
- `POST /api/groups`
- `PUT /api/groups/{groupId}`
- `DELETE /api/groups/{groupId}`
- `GET /api/groups/{groupId}/home`
- `GET /api/groups/{groupId}/members`
- `POST /api/groups/{groupId}/invites`
- `GET /api/groups/{groupId}/checkins/status`
- `GET /api/groups/{groupId}/checkins`
- `GET /api/groups/{groupId}/checkins/today`
- `POST /api/groups/{groupId}/checkins`
- `DELETE /api/groups/{groupId}/checkins/{checkInId}`
- `GET /api/groups/{groupId}/vlog-map/today`
- `GET /api/groups/{groupId}/mood-sync/today`
- `POST /api/groups/{groupId}/mood-sync/generate`
- `GET /api/groups/{groupId}/daily-logs/today`
- `GET /api/notifications`
- `PUT /api/notifications/{notificationId}/read`
- `PUT /api/notifications/read-all`
- `GET /api/groups/{groupId}/chat/messages`
- `POST /api/groups/{groupId}/chat/messages`
- `GET /api/settings`
- `PUT /api/settings`
