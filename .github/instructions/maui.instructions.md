---
applyTo: "maui/**"
---

# MAUI (Android) app instructions

- `maui/TheaterLog.Client` is the portable, platform-free client (sync, storage, API). Put behavior there when possible and cover it in `maui/TheaterLog.Client.Tests`. `maui/TheaterLog.App` is the Android MAUI UI; Android-only code lives in `Platforms/Android`.
- Validate client changes with `dotnet test maui/TheaterLog.Client.Tests` (no workload or SDK needed).
- Cloud sandboxes and Linux containers usually lack the Android SDK, Java and network access to `aka.ms`/`dl.google.com`, so a full `net10.0-android` build fails. Type-check the app instead with:

  ```bash
  dotnet workload install maui-android   # NuGet-only; do not pass --skip-manifest-update
  dotnet build maui/TheaterLog.App/TheaterLog.App.csproj -c Release -p:TheaterLogCompileCheck=true
  ```

  This compiles all shared app code against plain `net10.0`, swapping `Platforms/Android` for `CompileCheck/PlatformStubs.cs`. It produces no runnable app and skips Android resources, so it is a compile check only. Use `-c Release`; the Debug-only DevFlow agent has no `net10.0` build. When adding an Android-only type or method that shared code calls, add a matching stub there.
- A real Android build (`dotnet build maui/TheaterLog.App -f net10.0-android`) needs the Android SDK and JDK, as configured in `.github/workflows/ci.yml`.
- Page `Render(SessionState)` runs on every published state change, including each step of the background sync loop (every 30 s). Keep it idempotent: do not rebuild child views or reset loaded data unless their inputs actually changed.
