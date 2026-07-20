# TapMood API

ASP.NET Core API for TapMood. This repository is self-contained: its Docker
Compose file starts both the API and PostgreSQL.

## Run with Docker

Requirements: Docker Desktop with Docker Compose.

```powershell
git clone https://github.com/dattk2002/tap-mood-api.git
cd tap-mood-api
Copy-Item env.example .env   # optional; edit when integrations are needed
docker compose up --build
```

The defaults work without a `.env` file. A local `.env` is only needed to
override credentials or configure Google, Gemini, Cloudinary, and other
integrations. Never commit `.env`.

- API: `http://localhost:5198`
- Swagger: `http://localhost:5198/swagger`
- Health check: `http://localhost:5198/api/health`
- PostgreSQL: `localhost:5432`

Stop the services with `docker compose down`. To also remove the local database
volume, use `docker compose down --volumes`.

## Run without Docker

Start a PostgreSQL 17 instance, copy `env.example` to `.env` if your terminal or
IDE loads dotenv files, then provide the required environment variables and run:

```powershell
dotnet restore
dotnet run
```

The local launch profile exposes the API at `http://localhost:5198`.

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
