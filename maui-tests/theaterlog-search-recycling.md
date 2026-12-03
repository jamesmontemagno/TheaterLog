# Scenario: theaterlog-search-recycling

- **App:** TheaterLog
- **Platform:** Android
- **Preconditions:** TheaterLog Debug demo mode is running on Android with no unsaved viewing form open.
- **Steps:** 11

## Steps

1. Navigate to Log and verify its search field appears.
2. Search for `a` and verify Arrival's button appears.
3. Replace the query with `Spirited` and verify Spirited Away's button appears.
4. Search for `a` again and verify Arrival's button appears.
5. Clear the query and verify the search field is empty.
6. Search for `Arrival` and verify its button appears.
7. Navigate to Discover and verify its search field appears.
8. Search for `a` and verify Arrival's button appears.
9. Replace the query with `Spirited` and verify Spirited Away's button appears.
10. Search for `a` again and verify Arrival's button appears.
11. Tap Arrival's recycled button and verify movie details open.

## Replay

```json maui-test
{
  "schema": 1,
  "name": "theaterlog-search-recycling",
  "app": "TheaterLog",
  "platform": "Android",
  "preconditions": "TheaterLog Debug demo mode is running on Android with no unsaved viewing form open.",
  "steps": [
    {
      "seq": 1,
      "action": "navigate",
      "args": { "route": "//log/logroot" },
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "LogSearch" }, "verify": true }
      ]
    },
    {
      "seq": 2,
      "action": "fill",
      "target": { "automationId": "LogSearch" },
      "value": "a",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie329865" }, "verify": true }
      ]
    },
    {
      "seq": 3,
      "action": "fill",
      "target": { "automationId": "LogSearch" },
      "value": "Spirited",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie129" }, "verify": true }
      ]
    },
    {
      "seq": 4,
      "action": "fill",
      "target": { "automationId": "LogSearch" },
      "value": "a",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie329865" }, "verify": true }
      ]
    },
    {
      "seq": 5,
      "action": "fill",
      "target": { "automationId": "LogSearch" },
      "value": "",
      "asserts": [
        { "kind": "propEquals", "selector": { "automationId": "LogSearch" }, "name": "Text", "expected": "", "verify": true }
      ]
    },
    {
      "seq": 6,
      "action": "fill",
      "target": { "automationId": "LogSearch" },
      "value": "Arrival",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie329865" }, "verify": true }
      ]
    },
    {
      "seq": 7,
      "action": "navigate",
      "args": { "route": "//discover/discoverroot" },
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "DiscoverSearch" }, "verify": true }
      ]
    },
    {
      "seq": 8,
      "action": "fill",
      "target": { "automationId": "DiscoverSearch" },
      "value": "a",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie329865" }, "verify": true }
      ]
    },
    {
      "seq": 9,
      "action": "fill",
      "target": { "automationId": "DiscoverSearch" },
      "value": "Spirited",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie129" }, "verify": true }
      ]
    },
    {
      "seq": 10,
      "action": "fill",
      "target": { "automationId": "DiscoverSearch" },
      "value": "a",
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "OpenMovie329865" }, "verify": true }
      ]
    },
    {
      "seq": 11,
      "action": "tap",
      "target": { "automationId": "OpenMovie329865" },
      "asserts": [
        { "kind": "exists", "selector": { "automationId": "LogViewing" }, "verify": true }
      ]
    }
  ]
}
```
