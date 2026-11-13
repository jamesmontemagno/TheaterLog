# TheaterLog DevFlow demo

This is a short presenter script for the Android emulator. DevFlow and its Inspector are experimental; commands and UI may change.

## Before the demo

- Install the .NET MAUI Android workload, Android SDK, emulator, and the [MAUI CLI](https://github.com/dotnet/maui-labs/blob/main/docs/DevFlow/inspector.md).
- TheaterLog already references the DevFlow agent and registers it in Debug builds only.
- Boot one Android emulator. These instructions assume TheaterLog is the only DevFlow app running, so commands omit `--device` and `--platform`. Use explicit selectors if you connect multiple devices or apps.
- Run the commands from the repository root in PowerShell. Set `ANDROID_HOME` to your Android SDK directory if it is not already set.

In the first terminal, start the broker before launching the app and prepare the emulator-to-broker connection:

```powershell
cd maui/TheaterLog.App
maui devflow broker start
adb reverse tcp:19223 tcp:19223
```

Do not forward host port `19223` with `adb forward`: that port belongs to the broker. If an earlier command created that mapping, remove only it with `adb forward --remove tcp:19223`.

In a second terminal, build and run the sample-data app. Leave this command running:

```powershell
cd maui/TheaterLog.App
dotnet run -p:TheaterLogDemoMode=true -c Debug
```

Back in the first terminal, wait for the agent. This prepares Android port forwarding:

```powershell
maui devflow wait --timeout 120
```

The demo build uses fictional sample data and resets its in-memory diary on launch. Installing it replaces the installed build with the same package ID; do not uninstall an existing app to work around a signing mismatch without preserving its data first.

## 1. Connect from the CLI

**Say:** "DevFlow runs inside the Debug app. The broker discovers it, and we can inspect it from a terminal."

```powershell
maui devflow list
maui devflow agent status
maui devflow ui tree --depth 4
```

On the Circle tab, find the Settings control by its stable automation ID:

```powershell
maui devflow ui query --automationId OpenSettings
```

Tap it from the CLI. Watch Settings open in the emulator, then confirm it with a query:

```powershell
maui devflow ui tap --automationId OpenSettings
maui devflow ui query --text "Sample movies and friends" --wait-until exists --timeout 5 --fields "id,type,text"
```

Go back to the Circle tab before the replay in section 3:

```powershell
maui devflow ui navigate "//circle/circleroot"
```

If the agent is not found, run `maui devflow diagnose` and retry `maui devflow wait` while launching the Debug app.

If `list` is empty or `wait` times out, check `maui devflow agent status` anyway: direct CLI access can work even when broker discovery does not. For the default agent port, prepare direct access with `adb forward tcp:9223 tcp:9223`, then retry status and the UI commands above. If the app uses a different port, substitute that port and pass `--agent-port` to the CLI commands. A successful status response identifying TheaterLog confirms CLI connectivity; it does not confirm Inspector discovery.

## 2. Open the browser Inspector

**Say:** "This works outside Copilot too: the Inspector shows the running app and its visual tree."

```powershell
start http://localhost:19223/inspector/
```

Select **TheaterLog**. Explore the preview, tree, and properties. Keep the emulator visible alongside the browser. If TheaterLog is missing, broker discovery is not working yet, even if direct CLI commands succeed. Check `maui devflow diagnose`, confirm the broker is running and `adb reverse tcp:19223 tcp:19223` is set, then retry `maui devflow list`. Registration is automatic inside the Debug app; there is no separate register command.

On this Mac, the broker's `localhost` route returned HTTP 404 through the emulator's IPv4 reverse tunnel even though the Inspector loaded over IPv6. Starting the broker with IPv6 disabled for that process fixed registration without restarting the app. If this happens again, run the following in a dedicated macOS bash/zsh terminal and leave it running:

```bash
maui devflow broker stop
DOTNET_SYSTEM_NET_DISABLEIPV6=1 maui devflow broker start --foreground
```

In another terminal, run `maui devflow wait --timeout 120` and `maui devflow list`; TheaterLog should appear. Refresh the Inspector. This workaround affects only the broker process, not system-wide networking or the app's network security settings.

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

> Connect to the running TheaterLog Android app with DevFlow. Inspect the current screen, switch the app to the Retro Web '98 theme, and show me a screenshot. Verify the theme actually changed. Opened the screnshot in preview.

For a longer demo:

> Inspect the running TheaterLog app for a real layout or accessibility issue. Explain the evidence, fix it in the source, rebuild, and verify the result on the emulator.

Or replay the checked-in test:

> Use DevFlow to validate and replay `maui-tests\theaterlog-settings-tour.md` against the running demo app. Start from the Circle tab and report the step and assertion results.

If Copilot cannot access DevFlow, check its MCP configuration and connected agent rather than assuming it is connected. The browser Inspector is separate from the Mobile Device canvas.

## References

- [MAUI DevFlow Inspector](https://github.com/dotnet/maui-labs/blob/main/docs/DevFlow/inspector.md)
- [Recorded settings tour](maui-tests/theaterlog-settings-tour.md)
