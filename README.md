# P3D Live Weather

Free live weather for Prepar3D v5 on 64-bit Windows. It uses real METARs, NOAA GFS winds aloft and SIGMETs. No account or API key needed.

**Status:** tested on P3D 5.4.9. Still needs more testing in flight, above all with legacy clouds.

## Build

You need the .NET 10 SDK, the Visual Studio C++ tools with ATL, and the Prepar3D v5 SDK. Set `P3D_SDK` to the SDK's folder, then run:

```powershell
./build.ps1 -Installer
```

Close P3D, run `out/installer/P3DLiveWeatherSetup.exe`, then start P3D.

## Good to know

- With volumetric clouds, P3D shows one sky everywhere, so the weather follows your aircraft.
- Cloud tops, icing and turbulence are estimates, as METARs do not report them.
- For thinner clouds, it changes six values in P3D's `VolumetricClouds.cfg`. It keeps a backup, and you can turn this off in the app.

**For simulation only. Never use it for real flying.**

Weather data: NOAA/National Weather Service, changed to suit the sim. Not affiliated with, certified or endorsed by Lockheed Martin or NOAA. Prepar3D is a trademark of Lockheed Martin. Code under the [MIT licence](LICENSE).
