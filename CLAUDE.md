# OpenWX

A live weather engine for Prepar3D v5 (64-bit, Windows). It downloads real observations and model data, builds a consistent 3D weather picture around the aircraft, and injects it through SimConnect.

"Good" means, in this order: the sim never stutters or crashes, winds never jump in flight, surface weather matches the real METAR, winds aloft match the model, clouds look plausible.

## Hard constraints

- No paid API, API key, account or trial, for users or developers. If a source starts requiring one, drop it.
- Target P3D v5 only. The MSFS SimConnect docs and samples do not apply: MSFS dropped the weather-injection calls. The installed SDK headers are the authority on signatures. The SDK ships no docs on the weather string, so use the rules below.
- Never commit or redistribute Lockheed Martin SDK files. The SDK is installed at `D:\P3D\P3D-SDK`. The build reads `P3D_SDK` and falls back to that path; nothing else hard-codes it. Treat that folder as read-only.
- Never modify P3D's own install files. Our footprint is our folder, `%LOCALAPPDATA%\OpenWX`, one `add-on.xml` package, and, as the user approved, a Start menu shortcut, an entry in Windows' list of installed apps, and six values in `%APPDATA%\Lockheed Martin\Prepar3D v5\VolumetricClouds.cfg` (`CloudCut`, with a backup). Uninstalling removes or puts back all of it. Up to 0.7.1 the app was called P3D Live Weather, and setup moves its data over (`EarlierInstallation`).
- Do not decompile or copy from Active Sky, REX, FSUIPC or other weather engines. Public docs and observed behaviour are fine.

## Stack (decided)

- Engine, CLI and tests: C# on .NET 10, x64, nullable enabled, warnings as errors, xUnit.
- Sim link: a small C++ DLL, `WxBridge`, that links the SDK's static `SimConnect.lib` and exposes a plain C ABI for P/Invoke. Reason: the SDK's managed wrapper targets .NET Framework. Keep all logic out of the DLL. Build it x64 with toolset v142 or later. Release uses `/MD` with `SimConnect.lib`; Debug uses `/MDd` with `SimConnectDebug.lib`.
- Cloud add-on: `WxClouds`, a small C++ DLL built against the SDK's PDK headers, which P3D loads itself. See "The add-on" below.
- UI: `Wx.Tray`, a tray icon plus a small status window, in Windows Forms. It looks like P3D's settings screen; all colours and controls are in `Theme.cs`. Use no files of P3D for this. The same single file is the installer: it is setup when `WxBridge.dll` is not beside it, and the app when it is.
- Add a NuGet package only if it replaces 200+ lines of our code and is MIT, BSD or Apache licensed.

## Layout

```
src/Wx.Core/     Pure logic: parsing, GRIB2, fusion, smoothing, encoding. No I/O, no clock, no SimConnect.
src/Wx.Sources/  HTTP downloads, disk cache, retry
src/Wx.Sim/      ISimLink, P/Invoke wrapper, FakeSimLink
src/Wx.App/      Host, engine, scheduler, status, setup logic; no windows
src/Wx.Tray/     Tray icon, status window, setup dialog
src/Wx.Cli/      wxctl: fetch | plan | probe | replay | run
native/WxBridge/ C++ shim
native/WxClouds/ Add-on inside P3D that sets cloud layers and tops; no weather decisions in it
tests/           Unit tests; tests/fixtures/ holds real captured data
docs/sim-findings.md  What P3D was observed to do (the record of truth on sim behaviour)
docs/sim-checks.md    Visual checks that need a human at the sim
```

Data flow: sources -> `WeatherData` -> `WeatherField` (fusion) -> `IDepictionStrategy` -> `StationPlan` -> `WeatherEngine` (smoothing, what to send) -> encoder -> `ISimLink`. `WeatherHost` runs the engine once a second and handles reconnects and downloads.

## Commands

- `./build.ps1` builds everything. If it cannot find the SDK it skips the C++ parts and says so. `-Installer` also makes `out/installer/OpenWXSetup.exe`, which carries .NET, the app and the add-on.
- `dotnet test --filter Category!=Live` is the default check: offline, under 60 seconds.
- `dotnet test --filter Category=Live` hits real servers. Run it only after changing `Wx.Sources`.
- `wxctl fetch KSEA EGLL` gets the world's METARs, prints the parse rate and shows the P3D strings for those airports, with GFS winds above them. No sim needed.
- `wxctl probe strings` needs P3D running with a flight loaded. It injects test strings, reads them back and prints the differences.
- `wxctl probe clouds --label legacy|volumetric` changes clouds step by step and measures frame gaps. All probes replace the sim's weather and save a report in `out/probe/`.
- `wxctl probe tops` sets clouds with tops through our add-on inside P3D (`native/WxClouds`) and checks that text, layers, tops and haze arrive and stay, and what they cost in frame time. P3D must be restarted after the add-on changes.
- `wxctl probe airports [ID...]` sets real METARs at the given airports, or the 5 nearest, and compares the read-back. This is M1's sim check.
- `wxctl probe aloft [ID...] [--lift]` sets METARs with GFS winds above them at the 20 nearest airports, then compares wind at the aircraft with the model. `--lift` takes a parked aircraft up to 39,000 ft in steps and puts it back. This is M2's sim check.
- `wxctl plan --lat 51.47 --lon -0.45 --alt 35000` prints the exact strings that would be injected, with no sim needed.
- `wxctl replay` flies the recorded weather of both tracks through `FakeSimLink`, in both depictions and with cut clouds, and fails if anything changes too fast. This is M3's exit check. The default tests run it too.
- `wxctl replay --faults [--seed N]` flies 4 hours through the real host and downloads while the network, data, disk, clock and sim fail. This is M4's exit check, about 5 seconds. The default tests run it too, except for its memory check.
- `wxctl run` keeps the sim's weather live until Ctrl+C, and prints a line a minute comparing the aircraft's weather with what was sent. `--depiction SingleField|StationGrid` and `--sync-time true|false` override config.json. Only one program at a time may send live weather, so it refuses while the tray app does, and the other way round.

Create these in M0 and keep this list correct when they change.

## Data sources

Check URLs and formats against a live response before coding to them, and keep base URLs in config.

| Need | Source | Notes |
|---|---|---|
| METARs, worldwide | `https://aviationweather.gov/data/cache/metars.cache.csv.gz` | Rebuilt every minute. One download covers the world, so prefer it to per-station API calls. |
| Station positions | `https://aviationweather.gov/data/cache/stations.cache.json.gz` | Rebuilt daily. |
| SIGMETs | `https://aviationweather.gov/data/cache/sigmets.cache.json.gz` | Every 10 minutes at most. We use `TURB`, `MTW` and `ICE`. A null base means the ground, and one without a top is left out. `AREAS` has several polygons, some past 180 degrees. The weather works without this file. |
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

## Weather in P3D: what we know

This is a summary for P3D 5.4.9. `docs/sim-findings.md` holds the evidence and wins over it. Read the matching section there before changing how weather is sent.

**Sending**

- `WeatherSetModeGlobal` with station `GLOB` gives one weather everywhere. `WeatherSetModeCustom` gives each station its own.
- **An invalid string is not rejected.** It silently resets the station. The encoder is the only safeguard. `WEATHER_INVALID_METAR` means the station does not exist.
- Wind, temperature, pressure and visibility step at once, whatever the `Seconds` argument. All smoothing is ours. `Seconds` merges clouds only, and only legacy ones in custom mode.
- In custom mode an unmerged update freezes the sim for about 0.5 s, creating a station the same, removing one 1.3 s. So always merge, create few, never remove one in flight. In global mode an update costs next to nothing.
- P3D blends only the three nearest stations in the same map tile (7.5 degrees of longitude by 5.625 of latitude), by inverse square of distance. Its own airports count even if nobody set them. `SimAirspace` models this for tests.
- Exceptions arrive later. Match them to the command by packet ID.
- Do not call `WeatherSetModeServer`; it is deprecated. If something else changes the weather mode, leave the weather alone and tell the user until the next flight is loaded.
- One thread owns the SimConnect handle and pumps dispatch. Everyone else posts to its queue.
- Read-back shows what P3D stored, not what it draws. Clouds and rain need a picture.

**Volumetric clouds**

- **Each layer is drawn one change behind.** Send a near copy with every layer moved 100 ft, then the real sky.
- **P3D remembers each layer by its place in the list**, even through a clear sky. Fill the unused places with faint cloud far above (`VolumetricLayers`), or old clouds come back.
- Layers may not be identical, and we never let them overlap.
- Rain falls only if the lowest layer carries it, so all layers up to the one that rains get it.
- Heaped cloud is never drawn thinner than about 6,500 ft. Its bottom is drawn in steps of 625 m above sea level, but its top counts from the base we send. So the add-on gets the lowest base in the step (`VolumetricLayers.WithLowTops`), and the text keeps the reported one.
- Flat cloud (`ST`) has no gaps at any cover. So broken is sent as `5CU`, which has them (`VolumetricLayers.WithGaps`), and only overcast as `ST`.
- Flat cloud is also drawn at least 6,600 ft deep, and turns as blue as a clear sky when much deeper. So overcast deeper than 9,000 ft is sent as a solid low deck with thin ones of 2 and 3 oktas above (`VolumetricLayers.WithLight`).
- **The cut** (`ThinClouds` in config.json, on by default, a tick box in the app) lowers the upper part of `ST` strongly and of `CU` mildly in P3D's `VolumetricClouds.cfg`. P3D reads that file only when it starts, so `CloudCut` writes it only while P3D is closed, and the file then tells what a running P3D has read. The tray app writes it; `wxctl` only looks. With the cut, `ST` is drawn 2,500 ft deep if asked for 7,000 and 5,000 if asked for 12,000, and only without holes if its base is on a height step (`VolumetricLayers.ForCut`). So there the plan holds the drawn depth. Deeper overcast becomes `8ST`, `5ST` and `8ST` decks, the upper ones 200 ft above a step, or the sky below turns blue. `CU` comes out about 5,000 ft deep. The rules above are for P3D without the cut.
- Haze fills the air up to the lowest cloud in the string, unless we send a depth.
- A string alone cannot set tops. P3D then uses a fixed thickness per cloud type.

**The add-on (`native/WxClouds`)**

- It runs inside P3D, so a fault of ours can crash the sim. Keep it small: check every value, decide nothing, and stop for good after a fault.
- It takes a string and the cloud layers through shared memory and applies both in one frame. `CloudLink.h` and `SharedMemoryAddOn.cs` must agree. When the layout changes, raise the number in the shared memory's name in both.
- The user approved it for cloud layers and tops. Ask before using the PDK for anything else.
- P3D locks the DLL while it runs. To update it, ask the user to close P3D, then copy `WxClouds.dll` and `add-on.xml` to `Documents\Prepar3D v5 Add-ons\OpenWX`.
- P3D drops the turbulence, icing and top shape of clouds set this way. So clouds' turbulence goes into the wind layers instead (`Hazards.WithClouds`).
- Turbulence levels are much weaker than their names, so `Hazards.ToTurbulence` sends one higher. A layer reaches halfway to its neighbours.
- `CloudTopLink` sends plain strings through SimConnect while the add-on is missing, silent or refuses. The string carries only the ceiling, as the lowest layer.

SDK files worth opening (under the SDK root):

- `inc/SimConnect/SimConnect.h`: search for `SimConnect_Weather`, and `SIMCONNECT_EXCEPTION_WEATHER` for error codes.
- `inc/PDK/IWeatherSystem.h` and `WeatherSystemTypes.h`: what the add-on uses.

### String format (not a standard METAR)

`KSEA&A131 000000Z 00000KT&D985NG 100KM&B-581&D3048 2CU053&CU000FNMN-19N 15/05 Q1013 @@@ 65 15 270 20 | 196 15 270 25 |`

Sections are space-separated and must stay in this order:

1. Station: 3-4 characters. `&A` elevation appears on read; it must not be present on write. Omit the word `METAR`.
2. Time: `DDHHMMZ`, ignored on write.
3. Surface wind: `DDDSSSKT` or `DDDSSSGXXKT`, plus `&D` depth in metres, turbulence (`N L M H S`) and shear (`G M S I`). Then optional `XXXVYYY`.
4. Visibility: `NNKM`, `NNNNNDV` (metres) or statute miles, plus `&B` base and `&D` depth in metres. Repeatable for layers. The base of the first is ignored: it starts 1,500 m below the station, and the depth counts from there. Send `KM` from 10 km up, as `10000NDV` means unlimited.
5. Conditions: like a METAR, except patches is `DC` (not `BC`) and ice pellets is `PE` (not `PL`). P3D ignores this section and works it out from the clouds and temperature, so do not send it.
6. Cloud: `CCCNNN` or `NTTNNN` (N oktas, type TT, base in 100s of feet), plus `&TT000FTPQBBBI`: type, `000` (deviation, not the top), top shape (`F R A`), turbulence (`N L M H S`), precipitation rate (`V L M H D`), precipitation type (`N R F H S`; send only `N R S`), precipitation base, icing (`N T L M S`). Only `CI ST CU CB` are native types. Thunder comes from a `CB`.
7. Temperature: `TT/DD`, plus `&A` altitude in metres above the station. Negatives take a minus sign, never `M`.
8. Pressure: `A2992` or `Q1013`. Prefer `A`, which is finer.
9. Winds aloft: we use the `&A` groups after the surface wind, in metres above the station, with matching `&A` temperatures. The other form, `@@@ alt temp dir speed | ...`, makes P3D invent turbulence. Never send both.

At most 19 wind and 19 temperature layers above the surface, and 2000 characters. One temperature layer more and the surface temperature is garbage. Drop whole layers to fit; never cut the string itself.

All encoding lives in one class, `ObservationEncoder`, with a matching decoder so tests can round-trip.

### Two ways to show the weather

SimConnect does not report which clouds are on, so the user sets `Depiction` in config.json. Both share the wind, temperature and pressure logic.

- `SingleField` (the default): one weather state that follows the aircraft, in global mode. For volumetric clouds, which show one sky everywhere. All reported layers, with tops, through the add-on. The sky is a blend of the METARs around (`SkyBlend`), or the airport's own when low and near one. It changes one okta a layer at a time, at most every 30 s (`SkySteps`), because any change shows from horizon to horizon.
- `StationGrid`: many stations in custom mode. For legacy clouds, with or without Enhanced Atmospherics. No tops yet.

### The sim's clock

`SyncTime` in config.json, off by default, keeps the sim on real time (`ClockSync`). We set UTC only, with the `ZULU_*_SET` events, and P3D works out the local time. It corrects a difference of 30 s or more. Setting minutes and seconds is free, but the hour or day stops P3D for over a second and a large jump for up to 15 s, so small corrections never touch the hour. It waits while the sim is paused, in a menu or not at normal speed, and gives up until the next flight if the clock does not follow. Seen working while parked: M5-7 in `docs/sim-checks.md`.

## Engine rules

- Internal units are SI: metres, m/s, kelvin, pascals, radians, UTC. Convert only when parsing and encoding, and put the unit in the name (`altitudeM`, `windMps`).
- Interpolate wind as U/V components, never as direction and speed. All winds are true, not magnetic.
- Surface weather comes from the nearest METARs, winds aloft from GFS, with a blend between about 1,000 and 3,000 ft above ground. Every station takes its upper winds from the same GFS field, so flying between stations shows no step.
- Where METARs are sparse, such as oceans, add synthetic stations from GFS. IDs are `Q` plus three letters, since no ICAO region uses `Q`. Never remove them in flight.
- A METAR does not report cloud tops, icing or turbulence. Tops come from GFS humidity, and for storms from how high surface air would rise (`CloudTops`). Icing and turbulence are estimates too (`Hazards`): icing from cloud temperature, type and depth, turbulence from the Ellrod index of the GFS winds, surface wind and gusts. Estimates alone stop at moderate. A SIGMET makes turbulence moderate all over its area, and heavy only where the estimate agrees. Icing goes one level up in it. Mark what is derived in `wxctl plan`.
- Missing is not zero. Unreported values stay null until fusion fills them.
- Same snapshot, position, time and seed must give the same plan. Pass in clock and random source.

Starting values, all in config: 120 NM station radius, 60 stations at most, position check every 5 s, plan refresh every 5 min or 10 NM. At the aircraft, no change faster than 1 kt/s of vector wind, 0.1 hPa/s or 0.2 C/s. Send at most 10 SimConnect weather calls a second, nearest station first, and only for stations that changed.

## Verifying work

Report results at the level you actually reached:

1. Unit tests, including round-trips and fixtures from real data.
2. `wxctl replay` flies a recorded track through `FakeSimLink` and fails on any breach of the rate limits above. Run it after any change to fusion, smoothing or scheduling.
3. `wxctl probe` compares injected and read-back strings, plus `AMBIENT WIND VELOCITY`, `AMBIENT WIND DIRECTION`, `AMBIENT TEMPERATURE` and `SEA LEVEL PRESSURE` at the aircraft.
4. Pictures. You can photograph the P3D window and hold the aircraft at any height with the user's own harness, a separate private project. Its path is in `CLAUDE.local.md`, which stays out of git. Read its `README.md` first and follow it: the user starts P3D and says when it is ready, and nothing in that repo changes without asking. Keep scripts and pictures in `out/`, check that `wxctl run` is stopped if the test sends its own weather, and park the aircraft again afterwards.
5. The user in flight. Flicker, smoothness, long flights and anything stills cannot show. Add a check to `docs/sim-checks.md` with location, time, settings and what to look for, and say it is waiting on them.

Never describe sim behaviour as working from levels 1 or 2 alone. When a sim test says something is impossible, look for what the test itself left out: every layer was drawn all along, but our test moved only one. Fixtures are captured from real responses, not invented. For every unit conversion or packed-field calculation, write a test with an independently sourced expected value.

When P3D does something the docs do not say, add a line to `docs/sim-findings.md` with the P3D build, the exact string and the result.

## Milestones

Finish one before starting the next. Each ends with its exit check passing, a merge to `main` and a tag.

- **M0 Spike, M1 Surface, M2 Aloft, M3 Smooth, M4 Robust:** done, merged and tagged `m0` to `m4`. Checks that still need the user in flight are in `docs/sim-checks.md`.
- **M5 Product.** Done, merged and tagged `m5`, as version 0.6.0. The user dropped historical weather from the project.
  1. Cloud layers and tops with volumetric clouds. Done.
  2. Tray UI, settings, and an installer that includes the add-on. Done. What is left to check is M5-2 in `docs/sim-checks.md`.
  3. Icing and turbulence, with SIGMETs. Done. Turbulence is measured in flight; P3D never made ice from the icing we send. Stronger turbulence still needs the user in flight, M5-6 in `docs/sim-checks.md`.

## Git (local only)

- History lives in a local repo. Never add a remote, push, or create a hosted repo unless the user asks.
- Ignore `bin/`, `obj/`, `out/`, `.vs/`, logs, the download cache, local config, `CLAUDE.local.md`, compiled files, P3D's `VolumetricClouds.cfg`, and any SDK file (`SimConnect*.h`, `SimConnect*.lib`, `LockheedMartin.*.dll`, PDK headers). The repo is meant for GitHub, so keep personal data and paths of private projects out of files and commit messages. In `.gitattributes`, use `* text=auto` and mark `tests/fixtures/**` as `-text`, so line-ending changes cannot corrupt captured data.
- `main` always builds and passes the default tests. Do each milestone on a branch such as `m1-surface`. When its exit check passes, merge with `--no-ff` and add an annotated tag such as `m1`.
- Commit without asking, once per working change, with code, tests and doc updates together. Run the default tests first. Stage files by name and check `git status`, so stray files stay out.
- Message: an imperative subject under 72 characters with an area prefix (`encoder: use minus sign for negative temperatures`), then a body saying why. For sim behaviour, give the verification level reached.
- Trim fixtures to what the test needs, under 5 MB each.
- To undo committed work, use `git revert`. Ask before anything that loses history or uncommitted work: `reset --hard`, `clean`, force-deleting a branch, amending or rebasing commits on `main`.
- At the start of a session, read `git status` and `git log --oneline -15` to see where things stand. Leave uncommitted changes you did not make alone, and mention them.

## How to work here

- Say in a sentence or two what you plan to do, then do it. Give a short update when you start a major part or change the plan.
- Decisions above are settled. Reopen one only when evidence contradicts it, and show the evidence.
- If you think the add-on, or any other method, would handle something better than the current one, tell the user. Present the options with their gains, costs and risks, say which you recommend, and let the user choose before you switch. This applies to settled decisions too.
- Make ordinary choices yourself (names, structure, tuning values) and mention the notable ones at the end.
- Ask first before: adding a data source or a dependency outside the rule above, writing anywhere outside the repo and our own folders, or cutting a milestone's exit check.
- Build what the current milestone needs. No speculative abstractions or options.
- Read the specific SDK header or doc section you need, not whole files. `SimConnect.h` is long; search it.
- Fix the cause of a failing test. Do not loosen a tolerance or delete a fixture to make it pass.
- End each task with: what changed, which verification level it reached, and what still needs the sim.