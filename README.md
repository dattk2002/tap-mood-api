# TapMood API

ASP.NET Core Minimal API cho app TapMood. API dang dung in-memory data de co the test nhanh qua Swagger truoc khi them database.

## Yeu cau

- .NET SDK 10.0 hoac moi hon.

## Chay API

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

## Nhom endpoint chinh

- `GET /api/me`
- `GET /api/groups`
- `GET /api/groups/{groupId}`
- `POST /api/groups`
- `GET /api/groups/{groupId}/home`
- `GET /api/groups/{groupId}/members`
- `POST /api/groups/{groupId}/invites`
- `GET /api/groups/{groupId}/checkins/status`
- `GET /api/groups/{groupId}/checkins`
- `GET /api/groups/{groupId}/checkins/today`
- `POST /api/groups/{groupId}/checkins`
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
