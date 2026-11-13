# Scenario: theaterlog-settings-tour

<!-- Recorded by MAUI DevFlow. The fenced ```json maui-test block below is the source of
     truth for replay; edit the prose freely but keep that block valid. -->

- **App:** TheaterLog
- **Platform:** Android
- **Recorded:** 2026-11-13T01:38:36.4291821+00:00
- **Preconditions:** TheaterLog Debug demo mode is running on Android, with the Circle tab open.
- **Steps:** 10
- **End state:** The viewing form is populated but not saved; no diary entry is created.

## Steps

1. Tap #OpenSettings and verify the demo settings appear.
2. Go back and verify the Circle settings button is available again.
3. Navigate to the Log tab via `//log/logroot` and verify the movie search field appears.
4. Search for `Arrival` and verify its movie-card button (#OpenMovie329865) appears.
5. Tap #OpenMovie329865 and verify the log-viewing button appears.
6. Tap #LogViewing and verify the viewing form appears.
7. Choose the Amazing reaction using #SelectReaction-amazing.
8. Choose At cinema and verify the venue field appears.
9. Fill #VisitLocation with `Moonbeam Picture House` and verify the value.
10. Fill #VisitReview with `A beautiful movie night. The ending stayed with me.` and verify the value. Leave the form open without tapping Save.

## Replay (machine-readable — source of truth)

```json maui-test
{
  "schema": 1,
  "name": "theaterlog-settings-tour",
  "app": "TheaterLog",
  "platform": "Android",
  "recordedAt": "2026-11-13T01:38:36.4291821+00:00",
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
      "args": {
        "selector": {
          "automationId": "OpenSettings"
        }
      },
      "page": "//circle/circleroot",
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": {
            "text": "Sample movies and friends"
          },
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
          "selector": {
            "automationId": "OpenSettings"
          },
          "verify": true
        }
      ]
    },
    {
      "seq": 3,
      "action": "navigate",
      "target": null,
      "value": "//log/logroot",
      "args": {
        "route": "//log/logroot"
      },
      "page": "//circle/circleroot",
      "navigated": true,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": {
            "automationId": "LogSearch"
          },
          "verify": true
        }
      ]
    },
    {
      "seq": 4,
      "action": "fill",
      "target": {
        "automationId": "LogSearch"
      },
      "value": "Arrival",
      "args": {
        "selector": {
          "automationId": "LogSearch"
        },
        "text": "Arrival"
      },
      "page": "//log/logroot",
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": {
            "automationId": "OpenMovie329865"
          },
          "verify": true
        }
      ]
    },
    {
      "seq": 5,
      "action": "tap",
      "target": {
        "automationId": "OpenMovie329865"
      },
      "value": null,
      "args": {
        "selector": {
          "automationId": "OpenMovie329865"
        }
      },
      "page": "//log/logroot",
      "navigated": true,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": {
            "automationId": "LogViewing"
          },
          "verify": true
        }
      ]
    },
    {
      "seq": 6,
      "action": "tap",
      "target": {
        "automationId": "LogViewing"
      },
      "value": null,
      "args": {
        "selector": {
          "automationId": "LogViewing"
        }
      },
      "page": null,
      "navigated": true,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": {
            "automationId": "SelectReaction-amazing"
          },
          "verify": true
        }
      ]
    },
    {
      "seq": 7,
      "action": "tap",
      "target": {
        "automationId": "SelectReaction-amazing"
      },
      "value": null,
      "args": {
        "selector": {
          "automationId": "SelectReaction-amazing"
        }
      },
      "page": null,
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": []
    },
    {
      "seq": 8,
      "action": "tap",
      "target": {
        "text": "At cinema"
      },
      "value": null,
      "args": {
        "selector": {
          "text": "At cinema"
        }
      },
      "page": null,
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "exists",
          "selector": {
            "automationId": "VisitLocation"
          },
          "verify": true
        }
      ]
    },
    {
      "seq": 9,
      "action": "fill",
      "target": {
        "automationId": "VisitLocation"
      },
      "value": "Moonbeam Picture House",
      "args": {
        "selector": {
          "automationId": "VisitLocation"
        },
        "text": "Moonbeam Picture House"
      },
      "page": null,
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "propEquals",
          "selector": {
            "automationId": "VisitLocation"
          },
          "name": "Text",
          "expected": "Moonbeam Picture House",
          "verify": true
        }
      ]
    },
    {
      "seq": 10,
      "action": "fill",
      "target": {
        "automationId": "VisitReview"
      },
      "value": "A beautiful movie night. The ending stayed with me.",
      "args": {
        "selector": {
          "automationId": "VisitReview"
        },
        "text": "A beautiful movie night. The ending stayed with me."
      },
      "page": null,
      "navigated": false,
      "fragile": false,
      "screenshot": null,
      "asserts": [
        {
          "kind": "propEquals",
          "selector": {
            "automationId": "VisitReview"
          },
          "name": "Text",
          "expected": "A beautiful movie night. The ending stayed with me.",
          "verify": true
        }
      ]
    }
  ]
}
```
