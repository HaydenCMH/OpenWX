# P3D Live Weather

A live weather engine for Prepar3D v5 (64-bit, Windows). It downloads real observations and model data, builds a consistent 3D weather picture around the aircraft, and injects it through SimConnect.

"Good" means, in this order: the sim never stutters or crashes, winds never jump in flight, surface weather matches the real METAR, winds aloft match the model, clouds look plausible.

## Hard constraints

- No paid API, API key, account or trial, for users or developers. If a source starts requiring one, drop it.
- Target P3D v5 only. The MSFS SimConnect docs and samples do not apply: MSFS dropped the weather-injection calls. The installed SDK headers are the authority on signatures. The SDK ships no docs on the weather string, so use the ESP rules below.
- Never commit or redistribute Lockheed Martin SDK files. The SDK is installed at `D:\P3D\P3D-SDK`. The build reads `P3D_SDK` and falls back to that path; nothing else hard-codes it. Treat that folder as read-only.
- Never modify P3D's own install files. Our footprint is our folder, `%LOCALAPPDATA%\P3DLiveWeather`, and one `add-on.xml` package.
- Do not decompile or copy from Active Sky, REX, FSUIPC or other weather engines. Public docs and observed behaviour are fine.

## Stack (decided)

- Engine, CLI and tests: C# on .NET 10, x64, nullable enabled, warnings as errors, xUnit.
- Sim link: a small C++ DLL, `WxBridge`, that links the SDK's static `SimConnect.lib` and exposes a plain C ABI for P/Invoke. Reason: the SDK's managed wrapper targets .NET Framework. Keep all logic out of the DLL. Build it x64 with toolset v142 or later. Release uses `/MD` with `SimConnect.lib`; Debug uses `/MDd` with `SimConnectDebug.lib`.
- UI: tray icon plus a small status window. Nothing else until M5.
- Add a NuGet package only if it replaces 200+ lines of our code and is MIT, BSD or Apache licensed.

## Layout

```
src/Wx.Core/     Pure logic: parsing, GRIB2, fusion, smoothing, encoding. No I/O, no clock, no SimConnect.
src/Wx.Sources/  HTTP downloads, disk cache, retry
src/Wx.Sim/      ISimLink, P/Invoke wrapper, FakeSimLink
src/Wx.App/      Host, scheduler, tray UI
src/Wx.Cli/      wxctl: fetch | plan | probe | replay
native/WxBridge/ C++ shim
native/WxClouds/ Add-on inside P3D that sets cloud tops; no weather decisions in it
tests/           Unit tests; tests/fixtures/ holds real captured data
docs/sim-findings.md  What P3D was observed to do (the record of truth on sim behaviour)
docs/sim-checks.md    Visual checks that need a human at the sim
```

Data flow: sources -> `WeatherSnapshot` -> fusion -> `StationPlan` (list of stations with full profiles) -> smoothing -> encoder -> `ISimLink`.

## Commands

- `./build.ps1` builds everything. If it cannot find the SDK it skips `WxBridge` and says so.
- `dotnet test --filter Category!=Live` is the default check: offline, under 60 seconds.
- `dotnet test --filter Category=Live` hits real servers. Run it only after changing `Wx.Sources`.
- `wxctl fetch KSEA EGLL` gets the world's METARs, prints the parse rate and shows the P3D strings for those airports, with GFS winds above them. No sim needed.
- `wxctl probe strings` needs P3D running with a flight loaded. It injects test strings, reads them back and prints the differences.
- `wxctl probe clouds --label legacy|volumetric` changes clouds step by step and measures frame gaps. All probes replace the sim's weather and save a report in `out/probe/`.
- `wxctl probe tops` sets clouds with tops through our add-on inside P3D (`native/WxClouds`) and checks that text, layers, tops and haze arrive and stay, and what they cost in frame time. P3D must be restarted after the add-on changes.
- `wxctl probe airports [ID...]` sets real METARs at the given airports, or the 5 nearest, and compares the read-back. This is M1's sim check.
- `wxctl probe aloft [ID...] [--lift]` sets METARs with GFS winds above them at the 20 nearest airports, then compares wind at the aircraft with the model. `--lift` takes a parked aircraft up to 39,000 ft in steps and puts it back. This is M2's sim check.
- `wxctl plan --lat 51.47 --lon -0.45 --alt 35000` prints the exact strings that would be injected, with no sim needed.
- `wxctl replay` flies the recorded weather of both tracks through `FakeSimLink`, in both depictions, and fails if anything changes too fast. This is M3's exit check. The default tests run it too.
- `wxctl replay --faults [--seed N]` flies 4 hours through the real host and downloads while the network, data, disk, clock and sim fail. This is M4's exit check, about 5 seconds. The default tests run it too, except for its memory check.
- `wxctl run` keeps the sim's weather live until Ctrl+C, and prints a line a minute comparing the aircraft's weather with what was sent. `--depiction SingleField|StationGrid` overrides config.json.

Create these in M0 and keep this list correct when they change.

## Data sources

Check URLs and formats against a live response before coding to them, and keep base URLs in config.

| Need | Source | Notes |
|---|---|---|
| METARs, worldwide | `https://aviationweather.gov/data/cache/metars.cache.csv.gz` | Rebuilt every minute. One download covers the world, so prefer it to per-station API calls. |
| Station positions | `https://aviationweather.gov/data/cache/stations.cache.json.gz` | Rebuilt daily. |
| SIGMETs (M5) | `https://aviationweather.gov/data/cache/sigmets.cache.json.gz` | |
| Winds, temperature, humidity and cloud aloft | GFS 1.00 degree, bucket `https://noaa-gfs-bdp-pds.s3.amazonaws.com`, key `gfs.YYYYMMDD/HH/atmos/gfs.tHHz.pgrb2.1p00.fFFF` | Read the matching `.idx`, then fetch only the needed records by HTTP Range. |
| GFS fallback | NOMADS, `https://nomads.ncep.noaa.gov/pub/data/nccf/com/gfs/prod/`, same file layout | Takes `.idx` and byte ranges like the bucket, so the GRIB filter is not needed. Pause between requests, as the site asks. Answers 403 "Request for Future Data" for runs not out yet. |
| Optional fallback | Open-Meteo | Keyless, but non-commercial only, under 10,000 calls a day, CC-BY attribution. Off by default. |

- Send a descriptive User-Agent. Aviationweather.gov allows 100 requests a minute; our own budget is one METAR download per 5 minutes and one GFS pull per forecast hour.
- Use conditional requests, exponential backoff with jitter, and a disk cache that survives restarts.
- When a source is down, keep the last good data and show its age. Older than 3 hours: blend surface weather toward GFS. Never inject an empty or partly parsed snapshot.
- Find CSV columns by header name, not position. Take weather and cloud groups from `raw_text`.
- GFS cycles (00/06/12/18Z) appear hours after their nominal time. Probe backward for the newest complete one.
- GRIB2: decode grid template 3.0 and data templates 5.0, 5.2 and 5.3 ourselves; fail clearly on others. Test against values extracted with wgrib2 or ecCodes and stored as fixtures. Mind the north-to-south row order, 0-360 longitudes and sign-magnitude integers.
- GFS records: `UGRD VGRD TMP HGT RH TCDC` on pressure levels 1000-100 hPa, plus `PRMSL`, surface `CAPE`, 2 m `TMP` and `DPT`, 10 m wind. Use `HGT` for level altitude, never a standard-atmosphere guess. Interpolate in time between two forecast hours.

## SimConnect weather: what we know

Call signatures are confirmed in the installed SDK. String rules come from the older ESP docs and v5 may differ, so `docs/sim-findings.md` wins over this section.

- For per-station weather, call `WeatherSetModeCustom`, then `WeatherCreateStation`, then `WeatherSetObservation`. `WeatherSetModeGlobal` with station `GLOB` gives one weather state everywhere.
- The `Seconds` argument of `WeatherSetObservation` merges clouds only, and only in custom mode. It does not smooth wind, pressure or visibility; our smoothing must.
- `CreateStation` on an existing station raises an "unable to create" exception. That is harmless: carry on and set the observation.
- Exceptions arrive asynchronously. Record the packet ID after each send so an invalid-METAR exception can be logged with its string.
- P3D models weather only within about 128 km (69 NM) of the aircraft, per `IWeatherSystem.h`. Stations beyond that matter only as we approach them.
- Do not call `WeatherSetModeServer`; its mode is marked deprecated in the header. Watch for weather-mode events, so we notice when the user or another add-on changes mode, then pause and tell the user.
- One thread owns the SimConnect handle and pumps dispatch. Everyone else posts to its queue.
- Strings have a 2000-character limit. Trim the least important layers to fit; never cut the string itself.

SDK files worth opening (under the SDK root):

- `inc/SimConnect/SimConnect.h`: search for `SimConnect_Weather`, and `SIMCONNECT_EXCEPTION_WEATHER` for error codes.
- `SimConnect Samples/WeatherStation/WeatherStation.cpp`: smallest working connect, dispatch and weather-read loop.
- `inc/PDK/IWeatherSystem.h` and `WeatherSystemTypes.h`: the in-process alternative, below.

The PDK's `IWeatherSystemV500` can edit a station's cloud, wind, temperature and visibility layers directly, and offers `ReloadWeather` and `GetEnhancedAtmospherics`. It runs inside the sim, so a fault of ours crashes P3D. Use it only if M0 shows SimConnect cannot do something essential, and ask first.

### String format (not a standard METAR)

`KSEA&A131 000000Z 00000KT&D985NG 100KM&B-581&D3048 2CU053&CU000FNMN-19N 15/05 Q1013 @@@ 65 15 270 20 | 196 15 270 25 |`

Sections are space-separated and must stay in this order:

1. Station: 3-4 characters. `&A` elevation appears on read; it must not be present on write. Omit the word `METAR`.
2. Time: `DDHHMMZ`, ignored on write.
3. Surface wind: `DDDSSSKT` or `DDDSSSGXXKT`, plus `&D` depth in metres, turbulence (`N L M H S`) and shear (`G M S I`). Then optional `XXXVYYY`.
4. Visibility: `NNKM`, `NNNNNDV` (metres) or statute miles, plus `&B` base and `&D` depth in metres. Repeatable for layers.
5. Conditions: like a METAR, except patches is `DC` (not `BC`) and ice pellets is `PE` (not `PL`). P3D ignores this section and works it out from the clouds, so do not send it.
6. Cloud: `CCCNNN` or `NTTNNN` (N oktas, type TT, base in 100s of feet), plus `&TT000FTPQBBBI`: type, `000`, top shape (`F R A`), turbulence (`N L M H S`), precipitation rate (`V L M H D`), precipitation type (`N R F H S`), precipitation base, icing (`N T L M S`). Only `CI ST CU CB` are native types.
7. Temperature: `TT/DD`, plus `&A` altitude in metres. The docs say negatives take a minus sign; one public FSX project uses `M`. Settle this in M0.
8. Pressure: `A2992` or `Q1013`. Prefer `A`, which is finer.
9. Winds aloft: `@@@ alt temp dir speed | ...` with altitude in 100s of feet, Celsius, degrees, knots. The altitude is the top of the layer. The alternative `&A` groups after surface wind carry turbulence. Use one form, never both.

All encoding lives in one class, `ObservationEncoder`, with a matching decoder so tests can round-trip.

### Enhanced Atmospherics and volumetric clouds

P3D v5 appears to handle several weather stations poorly with volumetric clouds on. So the design has two depiction strategies behind `IDepictionStrategy`:

- `StationGrid`: many stations. For legacy clouds, with or without Enhanced Atmospherics.
- `SingleField`: one weather state for the aircraft's surroundings, updated rarely and only when the change is worth a cloud redraw. For volumetric clouds.

SimConnect has no call that reports which mode is on, so make it a user setting. M0 confirms or rejects the split. Wind, temperature and pressure logic is shared by both.

## Engine rules

- Internal units are SI: metres, m/s, kelvin, pascals, radians, UTC. Convert only when parsing and encoding, and put the unit in the name (`altitudeM`, `windMps`).
- Interpolate wind as U/V components, never as direction and speed. All winds are true, not magnetic.
- Surface weather comes from the nearest METARs, winds aloft from GFS, with a blend between about 1,000 and 3,000 ft above ground. Every station takes its upper winds from the same GFS field, so flying between stations shows no step.
- Where METARs are sparse, such as oceans, add synthetic stations from GFS. IDs are `Q` plus three letters, since no ICAO region uses `Q`. Remove them when out of range.
- Cloud tops are on by default with volumetric clouds, set by `WxClouds` through the PDK, which the user approved (2026-12-23). `CloudTopLink` falls back to plain SimConnect strings while the add-on is missing, silent or refuses. With the add-on every reported layer is sent; the string carries only the ceiling.
- A METAR does not report cloud tops, icing or turbulence. Derive them from GFS humidity, temperature, CAPE and wind shear, and mark them as derived in `wxctl plan`.
- Missing is not zero. Unreported values stay null until fusion fills them.
- Same snapshot, position, time and seed must give the same plan. Pass in clock and random source.

Starting values, all in config: 120 NM station radius, 60 stations at most, position check every 5 s, plan refresh every 5 min or 40 NM. At the aircraft, no change faster than 1 kt/s of vector wind, 0.1 hPa/s or 0.2 C/s. Send at most 10 SimConnect weather calls a second, nearest station first, and only for stations that changed.

## Verifying work

You cannot see the sim, so report results at the level you actually reached:

1. Unit tests, including round-trips and fixtures from real data.
2. `wxctl replay` flies a recorded track through `FakeSimLink` and fails on any breach of the rate limits above. Run it after any change to fusion, smoothing or scheduling.
3. `wxctl probe` compares injected and read-back strings, plus `AMBIENT WIND VELOCITY`, `AMBIENT WIND DIRECTION`, `AMBIENT TEMPERATURE` and `SEA LEVEL PRESSURE` at the aircraft.
4. Appearance needs the user. Add a check to `docs/sim-checks.md` with location, time, settings and what to look for, and say it is waiting on them.

Never describe sim behaviour as working from levels 1 or 2 alone. Fixtures are captured from real responses, not invented. For every unit conversion or packed-field calculation, write a test with an independently sourced expected value.

When P3D does something the docs do not say, add a line to `docs/sim-findings.md` with the P3D build, the exact string and the result.

## Milestones

Finish one before starting the next. Each ends with its exit check passing, a merge to `main` and a tag.

- **M0 Spike.** Solution, build script, `WxBridge`, `wxctl probe`. Exit: `sim-findings.md` answers, on the user's v5 build: does a station set and read back; minus or `M`; which winds-aloft form survives; do `Q***` stations work; how do clouds behave with several stations under legacy and volumetric clouds; does an update cause a visible redraw or stutter.
- **M1 Surface.** METAR download, parser, encoder. Exit: 99% of a full captured METAR file parses, failures are logged, and `probe` matches at five airports.
- **M2 Aloft.** GFS download, GRIB2 decoder, wind and temperature profiles. Exit: decoded values match the reference fixtures; FL350 wind in the sim is within 5 kt and 10 degrees of the model.
- **M3 Smooth.** Scheduler, rate limits, station lifecycle, both depiction strategies. Exit: `replay` passes on a short-haul and an oceanic track.
- **M4 Robust.** Sim restart, network loss, pause, slew, time acceleration, clean exit. Exit: a 4-hour replay with injected faults ends with no unhandled errors and flat memory.
- **M5 Product.** Tray UI, settings, installer, `add-on.xml`, SIGMET turbulence, historical weather.

M0 needs the user's PC. If the sim is unavailable, build M1 and M2 up to their sim checks, and list what is still unproven.

## Git (local only)

- History lives in a local repo. Never add a remote, push, or create a hosted repo unless the user asks.
- If there is no repo yet, run `git init -b main`, write `.gitignore` and `.gitattributes`, and commit them with this file before any code.
- Ignore `bin/`, `obj/`, `out/`, `.vs/`, logs, the download cache, local config, and any SDK file (`SimConnect*.h`, `SimConnect*.lib`, `LockheedMartin.*.dll`). In `.gitattributes`, use `* text=auto` and mark `tests/fixtures/**` as `-text`, so line-ending changes cannot corrupt captured data.
- `main` always builds and passes the default tests. Do each milestone on a branch such as `m1-surface`. When its exit check passes, merge with `--no-ff` and add an annotated tag such as `m1`.
- Commit without asking, once per working change, with code, tests and doc updates together. Run the default tests first. Stage files by name and check `git status`, so stray files stay out.
- Message: an imperative subject under 72 characters with an area prefix (`encoder: use minus sign for negative temperatures`), then a body saying why. For sim behaviour, give the verification level reached.
- Trim fixtures to what the test needs, under 5 MB each.
- To undo committed work, use `git revert`. Ask before anything that loses history or uncommitted work: `reset --hard`, `clean`, force-deleting a branch, amending or rebasing commits on `main`.
- At the start of a session, read `git status` and `git log --oneline -15` to see where things stand. Leave uncommitted changes you did not make alone, and mention them.

## How to work here

- Say in a sentence or two what you plan to do, then do it. Give a short update when you start a major part or change the plan.
- Decisions above are settled. Reopen one only when evidence contradicts it, and show the evidence.
- Make ordinary choices yourself (names, structure, tuning values) and mention the notable ones at the end.
- Ask first before: adding a data source or a dependency outside the rule above, writing anywhere outside the repo and our own folders, or cutting a milestone's exit check.
- Build what the current milestone needs. No speculative abstractions or options.
- Read the specific SDK header or doc section you need, not whole files. `SimConnect.h` is long; search it.
- Fix the cause of a failing test. Do not loosen a tolerance or delete a fixture to make it pass.
- End each task with: what changed, which verification level it reached, and what still needs the sim.