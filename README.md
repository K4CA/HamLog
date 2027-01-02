# HamLog

A native Windows ham radio logbook built with **.NET 10**, **C# 14**, **WPF** and **SQLite**.
It imports and exports ADIF, performs LoTW check-ins and check-outs, and listens for
WSJT-X UDP packets on port 2237.

![HamLog logbook](docs/logbook.png)

| LoTW check-in / check-out | WSJT-X bridge |
| --- | --- |
| ![LoTW page](docs/lotw.png) | ![WSJT-X page](docs/wsjtx.png) |

## Features

- **ADIF 3.1.4 import/export**
  - Header and multi-record files, length-delimited values, Unicode names and all common QSO fields.
  - Unrecognised ADIF fields are preserved per contact and written back on export.
  - Duplicate protection by callsign, UTC time, band and mode.
  - Import warnings (invalid callsigns, missing dates, malformed fields) are shown in the UI.
- **Logbook**
  - Manual QSO entry and editing, delete with confirmation.
  - Multiple station owner callsigns / profiles (current, previous, and portable callsigns) with a sidebar switcher and `MY CALL` column.
  - Search across call, my callsign, name, QTH, grid, country, notes and POTA/SOTA references.
  - Station callsign, band, mode and "LoTW confirmed" filters, plus multi-select bulk actions to assign a station profile or queue contacts for LoTW re-upload.
  - LoTW status per contact: pending, uploaded or confirmed.
- **LoTW check-in / check-out**
  - Single shared `lotw.arrl.org` login covering your current and previous callsign certificates.
  - Check-in automatically splits contacts by station callsign and **TQSL Station Location**, signs each batch with its matching Callsign Certificate and uploads the `.tq8` to LoTW.
  - Optional resubmission mode (`-a all`) and custom date ranges to update previously submitted LoTW data (such as historical QSOs under previous callsigns).
  - Check-out downloads confirmations (`qso_qsl=yes`) or all accepted QSOs & QSLs (`qso_qsl=no`) with `qso_withown=yes`, `qso_qsldetail=yes`, `qso_mydetail=yes`, and optional `qso_owncall` filtering.
  - Matches records by worked callsign, station callsign, band, mode family and UTC time (±30 minutes), filling in missing details; optional import of unmatched contacts preserves `STATION_CALLSIGN`.
  - Raw LoTW reports are kept in `%LOCALAPPDATA%\HamLog\lotw`.
  - Password is encrypted with Windows DPAPI when "Remember password" is enabled.
- **WSJT-X UDP bridge**
  - Listens on port **2237** (configurable) for WSJT-X, compatible with unicast and multicast.
  - Decodes both `QSO_LOGGED` and `LOGGED_ADIF` messages, plus `Status`, `Heartbeat` and other packet types.
  - Merges the two messages for one contact into a single log entry, using the ADIF start time and the QSO_LOGGED end time.
  - Auto-logs contacts with duplicate suppression, showing a live packet monitor with raw hex tooltips.
- **Space WX**
  - Sidebar button opens a color-coded solar weather window: solar flux, sunspots, Kp/A index, X-ray and proton flux, NOAA R/S/G scales, solar wind and the three-day geomagnetic forecast.
  - Live data from the NOAA Space Weather Prediction Center; feeds that are unavailable are listed and shown as "No data".
- **Database backup, restore & installer**
  - Consistent online SQLite backups (`Settings > Database > Back up database…`).
  - Restore a backed-up `.db` file overwriting existing data (`Restore backup…`), with SQLite integrity verification, an automatic pre-restore safety backup, automatic v1→v2 schema upgrade, and immediate reload without restarting.
  - Standard Windows 11 MSI installer (`installer/build-installer.ps1`) that installs the app to `Program Files\HamLog` and initializes `%LOCALAPPDATA%\HamLog\hamlog.db`.
- **Native dark UI**
  - Custom-chrome WPF window, amber/cyan accent palette, dark DataGrid, combo boxes, inputs and dialogs.
  - Demo mode and a built-in screenshot self-test for development.

## Requirements

- Windows 10 or Windows 11 (x64/ARM64).
- [.NET 10 SDK](https://dotnet.microsoft.com/download) to build from source (the default self-contained `.msi` installer bundles the .NET 10 Desktop Runtime; framework-dependent builds require the .NET 10 Desktop Runtime).
- [TrustedQSL (TQSL)](https://www.arrl.org/tqsl-download) for LoTW uploads, with a callsign certificate and station location configured for each callsign you upload.
- [WSJT-X](https://wsjt.sourceforge.io/) (optional) for automatic contact logging.

## Build and run

```powershell
dotnet build HamLog.slnx -c Release
dotnet run --project src/HamLog.App -c Release
```

Run the tests:

```powershell
dotnet test tests/HamLog.Core.Tests/HamLog.Core.Tests.csproj
```

Publish a framework-dependent Windows build (requires the .NET 10 Desktop Runtime):

```powershell
dotnet publish src/HamLog.App -c Release -r win-x64 --self-contained false -o publish
```

Try the app with demo contacts (uses a separate `demo.db`):

```powershell
dotnet run --project src/HamLog.App -- --demo
```

## Windows 11 Installer (MSI)

Build a standalone Windows Installer package (`.msi`) using the included WiX v6 installer project (WiX SDK packages restore automatically via NuGet—no separate WiX installation is needed):

```powershell
# Self-contained MSI (bundles the .NET 10 Desktop Runtime — no separate runtime install needed):
.\installer\build-installer.ps1

# Optional smaller framework-dependent MSI (requires .NET 10 Desktop Runtime on the target PC):
.\installer\build-installer.ps1 -FrameworkDependent

# Optional version override or skipping unit tests:
.\installer\build-installer.ps1 -Version 1.0.2 -SkipTests
```

The script writes `dist\HamLog-<version>-win-x64.msi` (or `dist\HamLog-<version>-win-x64-fd.msi` for framework-dependent builds) and follows standard Windows 11 installation methodology:

- **Interactive install**: Double-click the `.msi` for the standard Windows Installer wizard (customizable install folder, Start Menu and Desktop shortcuts, **Launch HamLog** on finish, and **Settings > Apps > Installed apps** registration).
- **Silent / unattended install**: `msiexec /i dist\HamLog-1.0.1-win-x64.msi /qn` (pass `INSTALLDESKTOPSHORTCUT=0` to omit the desktop shortcut).
- **Application & database layout**: Installs read-only application binaries to `C:\Program Files\HamLog` and initializes the installing user's writable SQLite database at `%LOCALAPPDATA%\HamLog\hamlog.db` (along with `logs\`, `lotw\`, and `backups\`) via `HamLog.exe --init-db`.
- **Upgrades & uninstall**: Running the installer when HamLog is already installed detects the existing installation (older or same version) and prompts whether to upgrade/reinstall. Choosing **Upgrade** replaces the existing installation with the new version instead of installing a side-by-side copy and preserves existing databases (auto-migrating older schemas with an automatic backup first); cancelling leaves the existing installation unchanged. Silent installs (`/qn`) upgrade an existing installation automatically. Uninstall through **Settings > Apps > Installed apps** or `msiexec /x` removes application files and shortcuts while leaving your logbook database, backups, and LoTW reports intact.

## WSJT-X setup

1. In WSJT-X open **Settings > Reporting**.
2. Set **UDP Server** to `127.0.0.1` and the port to `2237`.
3. Enable **Accept UDP requests** if you want WSJT-X to acknowledge requests.
4. Leave HamLog listening (the listener starts with the app unless you turn that off).

On first launch Windows Firewall may ask whether HamLog can receive UDP traffic. Allow it for
the network profile you use if WSJT-X runs on another machine; local `127.0.0.1` traffic works
without a firewall rule.

If WSJT-X is configured to send to a multicast group (for example `224.0.0.1`), enter that
group in the HamLog listener card as well. The listener learns the local port after binding,
so a different port can be used if 2237 is already taken.

Every logged packet is shown in the monitor. Contacts are written to SQLite when
`QSO_LOGGED` or `LOGGED_ADIF` arrives. WSJT-X sends both messages for many versions:
`QSO_LOGGED` carries the QSO **end** time while `LOGGED_ADIF` carries the **start** time.
HamLog merges them into one contact, keeps the ADIF start time and records the end time.

If you used an earlier HamLog version, existing pairs can be repaired in
**Settings > WSJT-X duplicate check > Remove duplicate pairs**. This creates a timestamped
database backup first and only touches obvious `QSO_LOGGED`/`LOGGED_ADIF` pairs; imported ADIF
history is left untouched.

### Demo note

The screenshot above uses generated demo contacts and a synthetic WSJT-X packet from the
self-test, so no real station data is shown.

## LoTW check-in and check-out

### One-time setup

1. Install TQSL and request/import a **Callsign Certificate** for your current callsign and any previous callsigns you plan to update in LoTW.
2. In TQSL create a **Station Location** for each callsign / operating QTH (for example `W1AW-Home` and `N1OLD-OldQTH`).
3. In HamLog open **Settings > Station callsigns & profiles** and click **Add station callsign** for each callsign you operate or have operated:
   - **Station callsign** — the over-the-air callsign (`STATION_CALLSIGN` and TQSL `-c`).
   - **Profile label** — a friendly label (for example `Home` or `Previous Call`).
   - **TQSL station location** — the exact Station Location name from step 2 (TQSL `-l`).
   - **Maidenhead grid** and **Operator callsign** — optional defaults (per ADIF/LoTW rules, `OPERATOR` must be a callsign, not a name).
   - **Active from / Active to (UTC)** — optional date range matching your Callsign Certificate dates.
4. In HamLog open **LoTW** and enter your single shared `lotw.arrl.org` account credentials:
   - **LoTW username** — your `lotw.arrl.org` login (covers all callsigns linked to your LoTW account).
   - **LoTW password** — the website password, *not* your TQSL certificate passphrase.
   - **TQSL path** — optional; HamLog auto-detects `Program Files\TrustedQSL\tqsl.exe`.
5. Click **Save settings**.

### Check in

Choose a **Station callsign / profile** (either **All configured callsigns (auto-split)** or one specific callsign such as a previous callsign), choose a **Date range** (preset or **Custom date range**), and click **Sign & upload to LoTW**. HamLog:

1. Selects pending QSOs (`LOTW_QSL_SENT` is not `Y`), or all matching QSOs in the range when **Resubmit already-uploaded QSOs (update LoTW data)** is checked.
2. Splits the contacts into separate ADIF files per `(Callsign, TQSL Station Location)` so every batch complies with ARRL's single-callsign/single-location signing requirement. QSOs with unconfigured or blank station callsigns are skipped with a warning rather than mis-signed.
3. Runs TQSL in batch mode for each batch:
   `tqsl -c CALL -l "Location" -d -a compliant -f ignore -o output.tq8 input.adi -x`
   (using `-a all` when **Resubmit already-uploaded QSOs** is checked).
4. POSTs each signed `.tq8` to `https://lotw.arrl.org/lotw/upload` with HTTP Basic auth and verifies LoTW's `.UPL.` acceptance response.
5. Marks each accepted batch's signed contacts as sent with today's date; contacts TQSL skipped stay pending (failures in one batch do not roll back or mis-mark other batches).

TQSL errors, out-of-date-range warnings, missing station locations, rejected uploads and network errors are shown in the upload/download status and the activity panel. A password-protected callsign certificate may prevent unattended signing.

### Check out

Choose an **Own callsign** (**All callsigns on account** or a specific callsign via `qso_owncall`), choose **Records to fetch** (**Confirmations only (QSLs)** via `qso_qsl=yes` or **All accepted QSOs & QSLs** via `qso_qsl=no`), pick a **Since** period, and click **Download from LoTW**.

HamLog requests the LoTW report with `qso_withown=yes`, `qso_qsldetail=yes`, and `qso_mydetail=yes`, matches records by worked callsign, station callsign (`STATION_CALLSIGN`), band, mode family and UTC time (±30 minutes), and updates `LOTW_QSL_SENT`, `LOTW_QSL_RCVD`, confirmation dates, and missing partner/station details. Unmatched records are counted and can optionally be imported as new contacts while preserving their `STATION_CALLSIGN`.

### Updating data for previous callsigns

1. Add a profile for each previous callsign under **Settings** with its TQSL Station Location and optional active date range.
2. To pull historical LoTW records for a previous callsign, select it under **Own callsign**, choose **All accepted QSOs & QSLs**, set **Since** to **Everything**, and enable **Import unmatched** if needed.
3. If older local contacts have no `MY CALL` set, filter the **Logbook** by `Unassigned`, select the rows, and use **Assign station…**.
4. To push corrected QSOs or updated TQSL Station Location details back to LoTW, edit the contacts (or update the TQSL Station Location), select the previous callsign profile on the **LoTW** page, check **Resubmit already-uploaded QSOs (update LoTW data)**, and upload.

LoTW has no separate "acknowledge" operation: uploading is the check-in and downloading is the check-out. Both directions update the logbook immediately.

## ADIF details

- Reader: ADIF header, `<EOH>`, `<EOR>`, length-prefixed and legacy length-less tags,
  case-insensitive field names, UTF-8 with a Latin-1 fallback, Unicode code-point lengths.
- Writer: ADIF 3.1.4 header with program version and UTC creation timestamp, deterministic
  field order, LoTW status dates, and preserved `APP_*`/unknown fields.
- Common fields include call, date/time on/off, band, frequency, mode/submode, RST, name,
  QTH, grid, country, state/county, email, comment, notes, power, contest fields, operator,
  station callsign/grid, DXCC/CQ/ITU zones, propagation/satellite, POTA/SOTA and QSL/LoTW flags.
- App-level duplicates are skipped by default; the importer reports how many records were
  imported, skipped and rejected.

## Data and privacy

- Database: `%LOCALAPPDATA%\HamLog\hamlog.db` (SQLite, WAL mode; override the data folder via the `HAMLOG_DATA_DIR` environment variable).
- Logs: `%LOCALAPPDATA%\HamLog\logs`.
- LoTW reports: `%LOCALAPPDATA%\HamLog\lotw`.
- Automatic backups: `%LOCALAPPDATA%\HamLog\backups` (including pre-migration, pre-cleanup, and pre-restore safety backups).
- **Settings > Database** offers:
  - **Back up database…** — writes a consistent online SQLite backup to a chosen `.db` file.
  - **Restore backup…** — verifies SQLite integrity and HamLog schema, confirms QSO/profile counts, saves a safety backup of your current database first, overwrites the active database (auto-upgrading older v1 backups if needed), and reloads all pages immediately without restarting.
  - **Open data folder** — opens `%LOCALAPPDATA%\HamLog` in File Explorer.
- CLI database initialization: `HamLog.exe --init-db` (with optional `--db <path>`) creates and initializes the SQLite database without opening the UI.
- LoTW passwords are only stored when "Remember password" is checked, encrypted with
  Windows DPAPI for the current user. Nothing is sent to a third-party service: ADIF stays
  local and LoTW traffic goes directly to ARRL over HTTPS.

## Project layout

```
HamLog.slnx
installer/              WiX v6 Windows Installer (.msi) project and build script
src/
  HamLog.Core/          ADIF, SQLite repository, LoTW client/TQSL, WSJT-X parser/listener
  HamLog.App/           WPF host, dark theme, views and MVVM view models
tests/
  HamLog.Core.Tests/    xUnit tests for ADIF, repository, UDP, LoTW and HTTP
docs/                   screenshots
```

### Self-test / screenshots

The WPF app contains a hidden smoke test that boots the real window with demo data, visits
every page, exercises the UDP ingest pipeline with a synthetic WSJT-X packet, renders PNGs
and writes a result file:

```powershell
dotnet run --project src/HamLog.App -- --selftest --screenshot C:\Temp\hamlog-shots
```

It is a development aid; normal launches do not touch demo data.

## Notes and limitations

- LoTW requires a working internet connection, a valid TQSL certificate and station location.
- There is no online callsign lookup, awards tracking, contest scoring or cloud sync.
- QSL-card tracking is intentionally minimal (import/export preserves QSL fields).
- All contact times are stored and displayed in UTC.
- The app is Windows-only because it uses WPF and DPAPI.
