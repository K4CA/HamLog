# HamLog design

This document explains how HamLog is put together and why: the structure, the rules the code
relies on, and the known weak spots. For features, setup and build commands, see
[README.md](README.md).

It describes version 1.0.1, database schema version 2.

## 1. Purpose and scope

HamLog is a single-user Windows desktop logbook for amateur radio contacts (QSOs). It has to:

- keep the operator's log safe in a local file they own;
- exchange contacts with other programs through ADIF without losing data;
- sign and upload contacts to ARRL's Logbook of the World (LoTW) and bring confirmations back;
- log contacts from WSJT-X automatically as they happen;
- support operators who have held several callsigns, each with its own certificate.

Callsign lookup, awards tracking, contest scoring, cloud sync and non-Windows platforms are out
of scope.

## 2. Architecture

```mermaid
flowchart TB
    subgraph App["HamLog.App (net10.0-windows, WPF)"]
        Views["Views (XAML)"] --> VMs["View models"]
        Host["AppHost<br/>composition root"] --> VMs
        SpaceWx["SpaceWX window"]
    end
    subgraph Core["HamLog.Core (net10.0, no UI)"]
        Adif["Adif"]
        Lotw["Lotw"]
        Wsjtx["Wsjtx"]
        Data["Data (repositories)"]
        Solar["SpaceWeather"]
        Adif --> Data
        Lotw --> Adif
        Lotw --> Data
        Wsjtx --> Adif
        Wsjtx --> Data
    end
    VMs --> Adif & Lotw & Wsjtx & Data
    SpaceWx --> Solar
    Data --> DB[("hamlog.db<br/>SQLite")]
    Lotw --> TQSL["tqsl.exe"]
    Lotw --> ARRL["lotw.arrl.org"]
    WSJTX["WSJT-X"] -- "UDP 2237" --> Wsjtx
    SpaceWx --> NOAA["services.swpc.noaa.gov"]
```

| Project | Responsibility |
| --- | --- |
| `src/HamLog.Core` | Domain models, ADIF, SQLite, LoTW, WSJT-X and solar classification. Its only package dependency is `Microsoft.Data.Sqlite`. |
| `src/HamLog.App` | WPF UI, view models, settings, DPAPI, file logging, startup modes. |
| `tests/HamLog.Core.Tests` | xUnit tests for Core. |
| `installer/` | WiX v6 MSI project and its build script. |

**The main rule:** logic that can be tested without a window belongs in Core. Core does not know
about WPF, app settings or file locations. The app passes those in, often as delegates such as
`Func<QsoDefaults>`, so services always see the current station without depending on settings.

### Composition and startup

[AppHost](src/HamLog.App/Services/AppHost.cs) builds the whole object graph by hand. There is no
dependency injection container, because the graph is small and has one lifetime.

[App.xaml.cs](src/HamLog.App/App.xaml.cs) selects the startup mode:

| Arguments | Behaviour |
| --- | --- |
| none | Open `hamlog.db`, show the window, start the UDP listener if enabled |
| `--demo` | Same, using a separate `demo.db` seeded with sample contacts |
| `--init-db [--db <path>]` | Create or migrate the database, then exit (used by the installer) |
| `--selftest [--screenshot <dir>]` | Run the UI smoke test and exit with 0 or 1 |

## 3. Data model

The schema is in [LogbookDatabase.cs](src/HamLog.Core/Data/LogbookDatabase.cs).

| Table | Contents |
| --- | --- |
| `qsos` | One row per contact. Common ADIF fields have columns; everything else is JSON in `extra_fields`. |
| `station_profiles` | The operator's callsigns, each with grid, operator, TQSL station location and optional active dates. |
| `settings` | Key/value application settings. |

Rules the code relies on:

- **Times are UTC**, stored as `yyyy-MM-dd HH:mm:ss` text. This sorts correctly, so date ranges
  are plain string comparisons. `qso_date_utc` is the contact's *start*.
- **Values are normalized on write.** The repository upper-cases callsigns, modes and grids, and
  converts bands to ADIF names (`20m`). Invalid callsigns are rejected.
- **Unknown ADIF fields are preserved** in `extra_fields` and written back on export.
- **Paper QSL dates** (`QSLSDATE`, `QSLRDATE`) are kept there too. Only in LoTW's own reports are
  they read as LoTW dates.
- **At most one profile is the default.** The repository maintains this in the same transaction
  as each change, and promotes another profile if the default is removed.
- **`station_profile_id` is a soft link** with no foreign key. Deleting a profile clears the link
  but leaves the contact and its `my_callsign` intact.

### Duplicate detection

Three separate mechanisms answer three different questions:

| Question | Mechanism | Rule |
| --- | --- | --- |
| Is this the same record again? | `dedupe_key` unique index with `INSERT OR IGNORE` | Exact callsign, start second, band, mode and submode |
| Are these two WSJT-X messages for one contact? | `FindRecentWsjtxDuplicateAsync` | Same callsign and band, matching mode, start within 5 minutes, saved within the last 2 minutes, and exactly one has an instance ID |
| Which contact does this LoTW record confirm? | `FindLotwMatchAsync` | Same callsign and band, same mode family, within 30 minutes, no conflicting station callsign |

Editing a contact refreshes its `dedupe_key` when its identity changes. An edit that would make it
identical to another contact is rejected.

### Migration, backup and restore

`Initialize` runs at every start and is idempotent. It creates missing tables, adds missing
columns, and records the version in `PRAGMA user_version`. Upgrading from v1 turns the old
single-station settings into station profiles, after first trying to write a backup. A failed
pre-migration backup does not stop the database opening.

Backup and restore use SQLite's online backup API, not file copies, so they are consistent while
WAL mode is active. Restore checks integrity and schema, writes a safety backup, overwrites the
database, migrates it if it is older, and then reloads every page.

## 4. Key workflows

### 4.1 Station profiles

A profile maps to ADIF `STATION_CALLSIGN` and to TQSL's certificate (`-c`) and location (`-l`).
[StationProfileResolver](src/HamLog.Core/Models/StationProfile.cs) picks one for a contact:

1. the explicitly linked profile, if its callsign agrees with the contact;
2. otherwise profiles with the same callsign, narrowed by active dates, then grid;
3. otherwise the default among those left, or the first one.

If no profile has the contact's callsign, it returns nothing. It never falls back to an unrelated
default, because that could sign a contact under the wrong callsign.

### 4.2 LoTW upload ("check-in")

[LotwService](src/HamLog.Core/Lotw/LotwService.cs) orchestrates two replaceable parts:
`ITqslSigner`, which runs `tqsl.exe`, and `ILotwClient`, which handles HTTP.

```mermaid
sequenceDiagram
    participant S as LotwService
    participant R as Repository
    participant T as tqsl.exe
    participant L as LoTW
    S->>R: Get unsent contacts in range
    S->>S: Group by callsign and station location
    loop Each batch
        S->>T: Sign exported ADIF
        T-->>S: .tq8 file
        S->>L: POST .tq8
        L-->>S: Accepted or rejected
        S->>R: Mark batch as sent (if accepted)
    end
```

- **One batch per callsign and location**, because a TQSL signature covers exactly one of each.
  Contacts that cannot be assigned are skipped with a warning.
- **Batches are independent.** One failure does not undo or block the others.
- **The `.tq8` file decides whether signing worked**, not the exit code. TQSL can return a
  non-zero code after skipping some contacts and still produce a valid file.
- **Only contacts in the signed file are marked as sent.** When TQSL reports status 9 (some
  skipped), `SignedLogReader` reads the `.tq8` to see which were signed. The rest stay pending.
- **Acceptance must be explicit.** LoTW marks each reply `accepted` or `rejected`. A reply with
  neither counts as a failure, and the message tells the user to check LoTW before retrying.
- **Marking an accepted batch ignores cancellation**, so pressing Stop cannot leave accepted
  contacts recorded as unsent.
- **Failed batches keep their files** in `%TEMP%\HamLog\lotw` for diagnosis.

### 4.3 LoTW download ("check-out")

The service requests an ADIF report, saves the raw copy under `lotw\`, and matches each record to
the log. A match sets the LoTW flags and fills only *empty* fields, so LoTW never overwrites what
the operator entered. Unmatched records are counted, or imported if the user chose that.

Records are applied one at a time, so stopping midway keeps the work already done. Downloads have
a 5-minute timeout because LoTW can take minutes to prepare a report; uploads have 35 seconds.

### 4.4 WSJT-X ingestion

```mermaid
flowchart LR
    UDP["WsjtxListener"] --> Q["Channel"] --> P["WsjtxPacketParser"] --> I["WsjtxIngestService"]
    I --> DB[("SQLite")]
    I -- "events" --> UI["Packet monitor"]
```

- The receive loop only queues datagrams. One background worker parses and saves them, so a slow
  write does not hold up the socket and messages are handled in order.
- WSJT-X may send two messages per contact: `QSO_LOGGED`, used here for the **end** time, and
  `LOGGED_ADIF`, which has the **start** time. They can arrive in either order, so the second is
  merged into the first: the earlier time becomes the start, the later one the end.
- The parser tries three `QDateTime` layouts and accepts the first that yields a plausible
  contact, which covers differences between WSJT-X versions and clones.
- Malformed packets appear in the monitor as errors and do not stop the listener.

### 4.5 ADIF import and export

The reader is deliberately tolerant: it accepts missing headers, missing lengths, wrong lengths
and non-UTF-8 files, and reports warnings instead of failing. The writer is strict: ADIF 3.1.4,
UTF-8 and a fixed field order. Lengths count Unicode code points, not bytes. An import is
inserted in a single transaction.

### 4.6 Space weather

[SpaceWX](src/HamLog.App/Views/SpaceWX.xaml.cs) is a standalone window that fetches nine NOAA
feeds in parallel. Each feed can fail on its own and then shows "No data". Thresholds and colours
are pure functions in [SolarConditions](src/HamLog.Core/SpaceWeather/SolarConditions.cs), which
keeps them testable. This window uses code-behind rather than a view model.

## 5. User interface

The UI follows MVVM with small hand-written helpers (`ObservableObject`, `RelayCommand`,
`AsyncRelayCommand`) instead of a framework. `MainViewModel` owns the four pages: Logbook, LoTW,
WSJT-X and Settings. WPF data templates select the view for each page.

Pages do not reference each other. They raise events such as `DataChanged`, and `MainViewModel`
decides what to refresh. Most modal dialogs go through `IDialogService`; file pickers are opened
directly by the view models.

## 6. Concurrency

- Each operation opens its own pooled SQLite connection. WAL mode lets reads continue during a
  write, and a 5-second busy timeout absorbs short conflicts.
- The logbook and profile repositories each serialize their own writes with a semaphore.
- Core uses `ConfigureAwait(false)`; view models use `ConfigureAwait(true)`. WSJT-X events arrive
  on a worker thread and are marshalled to the UI by `WsjtxViewModel`.
- Logbook refreshes carry a version number, so a slow, outdated query cannot replace newer
  results. Search input is debounced by 350 ms.
- Only one LoTW transfer runs at a time.

## 7. Errors and logging

Expected failures, such as a rejected password, missing TQSL or a timeout, are returned as
outcome records with a message for the user. User cancellation is the exception: it propagates as
`OperationCanceledException`. Unexpected command and UI exceptions are caught centrally, logged
and shown.

Logs go to `logs\hamlog-yyyyMMdd.log`. Logging failures are swallowed so they cannot interrupt
the app.

## 8. Security and privacy

- **The log stays local.** HamLog contacts only LoTW and NOAA, and sends NOAA no log data.
- **The LoTW password** is stored only if the user chooses, encrypted with DPAPI for the current
  Windows user. A database restored under another account or PC needs the password again.
- **The database itself is not encrypted**, nor are its backups.
- **LoTW's report service takes the password in the URL query string**, over HTTPS. Messages from
  LoTW are therefore scrubbed of credentials before they are shown or logged.
- **LOTW Debug** is off by default and appends traffic to `LOTWData.txt` beside the executable.
  Passwords, authorization headers and cookies are redacted, but the username and contacts are
  not. The installer makes this one file writable by, and readable to, all local users.
- **UDP is unauthenticated.** The listener binds to all network interfaces, so any machine that
  can reach the port could add contacts. Windows Firewall is the only barrier.

## 9. Files and deployment

User data lives in `%LOCALAPPDATA%\HamLog`, or in `HAMLOG_DATA_DIR` if set:

```
hamlog.db    logbook, profiles and settings
backups\     automatic safety backups
logs\        application logs
lotw\        raw LoTW reports
```

The MSI installs for all users under `Program Files\HamLog`. It is x64 and includes the .NET
runtime by default. Installing over an older or equal version replaces it, and downgrades are
blocked. Uninstalling leaves user data alone.

## 10. Testing

- **Unit tests** cover ADIF, repositories, migration, profile resolution, packet parsing, LoTW
  workflows and solar thresholds. They use real temporary SQLite databases, with TQSL and HTTP
  replaced by fakes.
- **The self-test** starts the real window with demo data, visits every page, sends synthetic
  WSJT-X packets and saves screenshots. It catches XAML and wiring failures that the unit tests
  cannot, as there are no automated view model tests.
- **Not covered automatically:** real TQSL signing, live LoTW transfers and the installer.

## 11. Main design decisions

| Decision | Reason | Cost |
| --- | --- | --- |
| SQLite in one local file | No server, easy backup, works offline | Single user, no sync |
| Hand-written SQL, no ORM | One small schema, full control over SQLite features | Adding a field means editing several places |
| Columns for common fields, JSON for the rest | Fast filters without losing unknown data | `extra_fields` cannot be searched in the UI |
| Run TQSL instead of signing in-process | ARRL's tool owns certificates and rules | TQSL must be installed; a certificate passphrase can block unattended signing |
| No MVVM or DI framework | Few dependencies, easy to follow | Some boilerplate |

## 12. Known limitations

Found by reading the code while writing this document; none has been reproduced in a running app.

1. **Contacts edited before the duplicate-key fix may have outdated keys.** Edits now refresh
   `dedupe_key` when the callsign, start time, band or mode changes. Keys left behind by earlier
   edits are not repaired until one of those fields is changed again.
2. **The duplicate key ignores the station callsign.** Contacts with the same station, second,
   band and mode under two of the operator's callsigns are treated as one.
3. **Newer databases are not refused.** Opening a future schema version with this build resets
   `user_version` to 2.
4. **Large operations can freeze the window.** `Microsoft.Data.Sqlite` runs its async methods
   synchronously, and ADIF import starts on the UI thread.
5. **The version is defined in several places**: `AppInfo.Version`, `HamLog.App.csproj` and
   `HamLog.Installer.wixproj`. The installer's `-Version` option does not change `AppInfo`, which
   is what the UI and ADIF exports show.

## 13. Common changes

**Add a QSO field**

1. Add the property to `Qso`.
2. Add the column to `SchemaSql`, call `EnsureQsoColumn` for existing databases, and increase
   `CurrentSchemaVersion`.
3. Update the insert and update SQL, `BindQso` and `ReadQso` in `LogbookRepository`, plus the
   merge methods if the field can come from WSJT-X or LoTW.
4. Add the tag to `AdifMapper.KnownTags`, `AdifMapper.ToQso` and `AdifWriter.WriteQso`. A tag that
   is in `KnownTags` but not mapped is lost on import.
5. Add it to the QSO editor if users should edit it, and add a round-trip test.

**Add a page:** create the view model and view, add a data template in `MainWindow.xaml`, and add
a `NavItem` in `MainViewModel`. Note that `OnManageProfilesRequested` finds Settings by its
position in the list.

**Add a setting:** add the property to `AppSettings` and handle it in `ReloadAsync` and
`SaveAsync`.
