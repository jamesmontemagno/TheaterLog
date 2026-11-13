# TheaterLog DevFlow demo

This is a short presenter script for the Android emulator. DevFlow and its Inspector are experimental; commands and UI may change.

## Before the demo

- Install the .NET MAUI Android workload, Android SDK, emulator, and the [MAUI CLI](https://github.com/dotnet/maui-labs/blob/main/docs/DevFlow/inspector.md).
- TheaterLog already references the DevFlow agent and registers it in Debug builds only.
- Boot an Android emulator. This example uses `emulator-5554`; find yours with `adb devices` and replace the serial in the commands below.
- Run the commands from the repository root in PowerShell. Set `ANDROID_HOME` to your Android SDK directory if it is not already set.

Build the sample-data version and start the broker:

```powershell
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj -f net10.0-android -c Debug -p:TheaterLogDemoMode=true
maui devflow broker start
```

In a second terminal, start waiting for the agent. This prepares Android port forwarding:

```powershell
maui devflow wait --wait-platform Android --device emulator-5554 --timeout 120
```

While it waits, install and launch the app from the first terminal:

```powershell
$adb = Join-Path $env:ANDROID_HOME 'platform-tools\adb.exe'
& $adb -s emulator-5554 install -r 'maui\TheaterLog.App\bin\Debug\net10.0-android\com.refractored.theaterlog-Signed.apk'
& $adb -s emulator-5554 shell am force-stop com.refractored.theaterlog
& $adb -s emulator-5554 shell am start -n com.refractored.theaterlog/.MainActivity
```

The demo build uses fictional sample data and resets its in-memory diary on launch. Installing it replaces the installed build with the same package ID; do not uninstall an existing app to work around a signing mismatch without preserving its data first.

## 1. Connect from the CLI

**Say:** "DevFlow runs inside the Debug app. The broker discovers it, and we can inspect it from a terminal."

```powershell
maui devflow list
maui devflow agent status --platform android --device emulator-5554
maui devflow ui tree --depth 2 --platform android --device emulator-5554
```

On the Circle tab, find the Settings control by its stable automation ID:

```powershell
maui devflow ui query --automationId OpenSettings --platform android --device emulator-5554
```

Tap it from the CLI. Watch Settings open in the emulator, then confirm it with a query:

```powershell
maui devflow ui tap --automationId OpenSettings --platform android --device emulator-5554
maui devflow ui query --text "Sample movies and friends" --wait-until exists --timeout 5 --fields "id,type,text" --platform android --device emulator-5554
```

Go back to the Circle tab before the replay in section 3:

```powershell
maui devflow ui navigate "//circle/circleroot" --platform android --device emulator-5554
```

If the agent is not found, run `maui devflow diagnose --device emulator-5554` and retry `maui devflow wait` while launching the Debug app.

## 2. Open the browser Inspector

**Say:** "This works outside Copilot too: the Inspector shows the running app and its visual tree."

```powershell
start http://localhost:19223/inspector/
```

Select **TheaterLog**. Explore the preview, tree, and properties. Keep the emulator visible alongside the browser.

## 3. Replay a test

**Say:** "This is a Markdown test recorded from the live app. We can replay it and verify behavior, not just watch a recording."

1. In TheaterLog, return to the **Circle** tab and close any pushed pages.
2. In the Inspector, select **Load test**, then **Choose file**, and select `maui-tests\theaterlog-settings-tour.md`. If **Project tests** lists the test, you can select it there instead.
3. If the Inspector is read-only, take control when prompted. Select **Replay**.
4. Watch it open Settings, check for **Sample movies and friends**, go back, and check that **OpenSettings** exists. The replay report should show two passing steps and two passing assertions.

The app must be in Debug demo mode on the Circle screen at the start. The test drives the live app; only load and replay files you trust. Project test discovery can be unavailable when the broker cannot resolve the project path; **Choose file** still works.

## 4. Bring in Copilot

**Say:** "Now the agent can use the same live app as context while it works."

In the Copilot app or Copilot CLI, with DevFlow tools available, try:

> Connect to the running TheaterLog Android app with DevFlow. Inspect the current screen, switch the app to the Retro Web '98 theme, and show me a screenshot. Verify the theme actually changed.

For a longer demo:

> Inspect the running TheaterLog app for a real layout or accessibility issue. Explain the evidence, fix it in the source, rebuild, and verify the result on the emulator.

Or replay the checked-in test:

> Use DevFlow to validate and replay `maui-tests\theaterlog-settings-tour.md` against the running demo app. Start from the Circle tab and report the step and assertion results.

If Copilot cannot access DevFlow, check its MCP configuration and connected agent rather than assuming it is connected. The browser Inspector is separate from the Mobile Device canvas.

## References

- [MAUI DevFlow Inspector](https://github.com/dotnet/maui-labs/blob/main/docs/DevFlow/inspector.md)
- [Recorded settings tour](maui-tests/theaterlog-settings-tour.md)
