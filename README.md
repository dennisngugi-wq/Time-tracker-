# DDD Time Tracker, Windows package

| | |
|---|---|
| `web/` | The website. `cd web` then `npm install` (first time) then `npm run dev` starts the API and the site at http://127.0.0.1:5173 |
| `src/` | The API (`Prs.Api`) and shared contracts, started automatically by `npm run dev` (needs the .NET 8 SDK and Node.js) |
| `.env.local` | Database settings (Supabase). Delete it to use local MySQL |
| `TimeTracker-Setup.exe` | The Windows app: one file, install wizard included. Double-click it |
| `TimeTracker/` | Source of the Windows app |
| `build-installer.sh` | Rebuilds `TimeTracker-Setup.exe` (`./build-installer.sh` for this PC, `./build-installer.sh prod` once `TimeTracker/Config/appsettings.json` has your real server) |

## The installer
Welcome, then Install (live progress), then Finish. Per user, no administrator rights. It installs to
`%LOCALAPPDATA%\Programs\TimeTracker`, adds Start menu and optional desktop shortcuts, starts at every sign-in,
and appears in Windows "Apps & features" for removal. For IT: `TimeTracker-Setup.exe --silent` installs with no window.

The shipped exe is the **local** build (talks to http://127.0.0.1:5080, i.e. `npm run dev` on the same PC).
