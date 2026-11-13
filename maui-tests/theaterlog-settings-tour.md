# Scenario: theaterlog-settings-tour

<!-- Recorded by MAUI DevFlow. The fenced ```json maui-test block below is the source of
     truth for replay; edit the prose freely but keep that block valid. -->

- **App:** TheaterLog
- **Platform:** Android
- **Recorded:** 2026-11-13T01:38:36.4291821+00:00
- **Preconditions:** TheaterLog Debug demo mode is running on Android, with the Circle tab open.
- **Steps:** 2

## Steps

1. Tap #OpenSettings and verify the demo settings appear.
2. Go back and verify the Circle settings button is available again.

## Replay (machine-readable — source of truth)

```json maui-test
{
  "schema": 1,
  "name": "theaterlog-settings-tour",
  "app": "TheaterLog",
  "platform": "Android",
  "recordedAt": "2026-11-13T01:38:36.4291821\u002B00:00",
  "preconditions": "TheaterLog Debug demo mode is running on Android, with the Circle tab open.",
  "steps": [
    {
      "seq": 1,
      "action": "tap",
      "target": {
        "automationId": "OpenSettings",
        "text": null,
        "id": null,
        "typeIndex": null,
        "type": null,
        "index": null,
        "selectorKind": null
      },
      "value": null,
      "args": null,
      "page": "//circle/circleroot",
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": { "text": "Sample movies and friends" },
          "verify": true
        }
      ]
    },
    {
      "seq": 2,
      "action": "back",
      "target": null,
      "value": null,
      "args": null,
      "page": "//circle/circleroot",
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": { "automationId": "OpenSettings" },
          "verify": true
        }
      ]
    }
  ]
}
```
