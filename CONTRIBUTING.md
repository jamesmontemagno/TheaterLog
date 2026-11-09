# Contributing to TheaterLog

TheaterLog has a native SwiftUI iOS app, an Android .NET MAUI app, and a .NET
Azure Functions backend. Start with the [README](README.md) for supported
platforms, tool versions, local setup, API configuration, demo mode, and
on-demand validation.

## Development setup

- Backend: .NET 10 SDK, Azure Functions Core Tools v4 with .NET 10 support, and
  Azurite. Create your own untracked `backend/TheaterLog.Api/local.settings.json`.
  Live movie lookup needs your own TMDB token; unit tests do not.
- Android: .NET 10, `maui-android`, JDK 21, Android SDK API 36, and an API 26+
  emulator/device. Portable client tests need no Android workload.
- iOS: macOS and Xcode 26+. Use the committed Xcode project. If you change
  `ios/project.yml` or source/resource membership, regenerate with XcodeGen
  and include the resulting project changes.

Debug app builds do not default to the production API. Supply your own HTTPS
development endpoint or use the documented in-memory demo mode. Android retains
an endpoint previously saved on the device: use a disposable emulator or a
separate development package. Do not use production identities for development.

The optional Team Load canvas has its own authenticated GitHub/Copilot runtime
requirements. Its private-repository defaults and the separate marketing
repository are not prerequisites for building or testing the apps/backend.
You do not need production deployment or signing credentials to contribute.

## Changes and pull requests

Keep changes focused and explain the intended behavior, affected platforms, and
validation performed. Add regression tests for behavior changes. Preserve
local-first persistence, explicit sharing, identity isolation, and retry-safe
mutations. Keep backend, shared .NET contracts, and Swift wire models aligned.
Follow the platform guidance under `.github/instructions/`.

Open a pull request against `main`. The repository requires an approving human
review and the automatic Validate checks; administrators retain an emergency
bypass. Automated Copilot review is supplementary, not human approval.

Validate always starts, then routes jobs by changed paths. Unrelated jobs report
skipped checks. Required automatic check names are `changes`, `backend`,
`maui-client`, `android`, and `iOS build and archive`. Full iOS tests remain
manual-only: run them for relevant iOS behavior changes and before an iOS release,
not just the automatic compile/archive check.

Run the smallest checks covering your change:

```powershell
dotnet test backend\TheaterLog.slnx --configuration Release
dotnet test maui\TheaterLog.Client.Tests\TheaterLog.Client.Tests.csproj --configuration Release
dotnet build maui\TheaterLog.App\TheaterLog.App.csproj --configuration Release
```

For backend integration coverage, start Azurite as described in the README and
set `AZURITE_TESTS=true`. Without Android SDK/JDK, the documented
`-p:TheaterLogCompileCheck=true` Release build type-checks shared app code only;
it does not validate Android resources or produce a runnable app.

On macOS:

```sh
swift test --package-path ios
xcodebuild test -project ios/TheaterLog.xcodeproj -scheme TheaterLog \
  -destination 'platform=iOS Simulator,name=iPhone 17' CODE_SIGNING_ALLOWED=NO
```

Choose a simulator installed on your machine. Canvas-only changes can use
the dependency-free Node tests listed in the canvas README. Infrastructure
changes need the Bicep validation command in the root README.

## Issues, screenshots, and sensitive information

Use synthetic demo data for screenshots and reproducible reports. Include the
platform, reproduction steps, expected behavior, and relevant redacted errors.
Do not post credentials, recovery/invite codes, signing keys, real diary exports,
private reviews, personal theater locations, or production logs. Do not open a
public issue containing an unpatched security vulnerability.

Keep local settings, `.env` files, device data, populated deployment parameters,
and signing material out of Git. `.gitignore` is not a substitute for reviewing
the staged diff and any screenshots or other binary assets.

## Licensing

By submitting a contribution, you confirm you have the right to contribute it
under the project's [MIT license](LICENSE). Identify any third-party code or
assets you add, retain their licenses/notices, and update
[Third-party notices](THIRD-PARTY-NOTICES.md). Do not add movie artwork or
proprietary fonts on the assumption that TMDB access, attribution, or the root
MIT license grants redistribution rights.
