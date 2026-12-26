# Circle push notifications

## Delivery policy (#58)

Notifications on native iOS and Android are **off by default**, per device and per circle, with separate switches for movie logs, circle-wishlist additions, replies to shared visits, and reactions to your logs. Switching circles does not change these choices: opted-in circles can send alerts even when inactive. Enabling a switch requests OS notification permission; denying permission does not opt the device in. Joining/rejoining, withdrawing shares (which rotates membership), and recovering/switching identity require fresh opt-in. OS permission alone is not circle consent.

- A newly created viewing shared with a circle queues a log notification. Private viewings, edits (including sharing an existing private visit), and deletes do not.
- Each member's transition from not sharing to sharing a movie queues a wishlist notification. Replaying a mutation or redundantly saving an already-shared movie does not. A later remove/re-add is a new addition.
- A newly created reply on a shared visit queues a reply notification for the other circle members. Replaying the same reply ID does not enqueue another event; deleting the reply, visit, or relevant membership before delivery makes the queued event ineligible.
- Adding a reaction queues an emoji alert for the log owner only: “James reacted 🍿 to your log for Arrival.” Changing the emoji doesn't queue another alert; if the alert is still pending, it uses the current emoji. Removing the reaction cancels a pending alert. A later re-add is a new reaction.
- Log, wishlist, and reply recipients are other members in the authorized roster snapshot taken while forming the event. For all alert types, the same memberships must remain live at delivery, and only devices opted in before the event's timestamp and still opted in at delivery qualify. No self-notifications, retroactive backlog on opt-in, or cross-incarnation delivery.
- Delivery rechecks the source still exists and is shared, recipient membership, credential generation, device consent and current token ownership. Recovery invalidates old registrations immediately. Removing a member, leaving/deleting a circle and deleting an identity stop eligibility even if cleanup has not run.
- Alerts include circle display names and movie titles: “James just logged Arrival,” “Alex added Past Lives to your circle wishlist,” or “James replied to your log for Arrival.” Other recipients see the log owner's name instead of “your.” Those details can appear on the lock screen, depending on device preview settings. If the title is unavailable, the alert says “a movie.” No review, reply text, rating, invite, credential or recovery code is sent. The app can show system notifications while open; banners depend on device notification settings.
- APNs and FCM routing data include `eventId`, `kind` and the **recipient's** opaque `membershipId`, not a group ID or the actor's incarnation. A tap for the active membership opens Circle. A different live membership, resolved from a fresh directory read, becomes the active circle without a prompt (new shares then go there), and the app briefly shows **Switched to <circle>**, also announced to screen readers. Missing or stale targets never select a circle. A tap while an editor, sheet or dialog is open waits until it closes; it never dismisses unsaved work.

The device refreshes its registration while the app is active, including token changes. Registrations expire after 30 days without refresh; up to five active tokens per identity are supported. A global token-ownership claim prevents a device switched to another identity from receiving notifications for its old identity. Tokens and preferences are kept in Keychain / Android SecureStorage, not diary exports or logs. Demo/test isolation never registers for real push or contacts the notification service.

## First-time notification intro

After creating or joining a circle, the native apps offer a short, optional notification setup step. Existing members see the same intro the first time they visit the Circle page with push available. The automatic intro waits until Circle is visible rather than interrupting Settings, a detail page, or another sheet. It is not shown in demo mode, while server push is disabled or cannot be checked, or on Android builds without Firebase configuration.

All four choices start off. Selecting them does not request permission until you tap **Enable selected alerts**. Declining OS permission leaves notifications off. If you've already opted in on this device for your current circle, the intro shows which alerts are on without asking again or changing your choices. The device remembers that the intro was shown, even if you dismiss it or choose **Not now**. This does not carry over to another device and is separate from consent: you can still change individual alerts under **Settings → Manage Circles** for each circle.

## Backend and delivery guarantees

The backend defaults to disabled. Set `PUSH_ENABLED=true`, `NOTIFICATION_HUB_NAME` and `NOTIFICATION_HUB_CONNECTION_STRING` to enable it. Store the connection string in a secret store / Key Vault reference in Function app settings; never commit it. Use a hub-scoped SAS policy with **Send** permission only. Clients never receive hub credentials and cannot select notification recipients.

The Bicep template accepts `pushEnabled`, `notificationHubName` and secure `notificationHubConnectionString` parameters; it does not create a hub or upload APNs/FCM credentials. The production deployment workflow reads `PUSH_ENABLED` and `NOTIFICATION_HUB_NAME` environment variables and the `NOTIFICATION_HUB_CONNECTION_STRING` environment secret. Configure these in the GitHub `production` environment so redeployment preserves opt-in delivery. Defaults preserve disabled delivery and existing deployments.

`GET /notifications/configuration` returns `{ "enabled": false }` while disabled. Enabling delivery with an invalid/missing hub configuration fails host startup rather than pretending notifications are available. Authenticated `PUT /notifications/device` accepts:

```json
{
  "platform": "apple",
  "token": "<APNs device token, or FCM registration token for fcmV1>",
  "subscriptions": [
    {
      "groupId": "<circle UUID>",
      "membershipId": "<current incarnation UUID>",
      "logs": true,
      "wishlist": false,
      "replies": false,
      "reactions": false
    }
  ]
}
```

`subscriptions` replaces the complete set for this token. Send one entry per subscribed circle (maximum five), with at least one enabled kind, or `[]` to disable all alerts. Omit the legacy top-level group and switches or set them to null IDs and false switches. When `subscriptions` is absent, the original top-level fields still register one circle or disable all. Existing single-circle device rows retain their original opt-in times. Responses contain only the service's `enabled` flag, never a token. Enabled registration is atomically fenced against identity recovery/deletion and membership changes. Platform/token validation and normal authenticated rate limits apply. Refresh preserves consent times for unchanged switches in each membership; retiring one subscription leaves the others intact.

Log and wishlist events commit in the **same identity-partition transaction** as their originating mutation. Reply events commit with the comment in the shared-visit owner's partition, using a deterministic ID derived from the visit and reply IDs so a retried reply cannot enqueue twice. The worker verifies the reply author, owner, shared visit, live memberships, and opted-in recipient again before delivery. A bounded timer worker scans identities using a durable cursor, retries failures with backoff and expires events after 24 hours. Successful device sends are checkpointed in the event. A crash between provider acceptance and checkpointing can resend: this is **at-least-once**, not exactly-once or guaranteed device delivery. Disabling push pauses delivery; expiration cleanup continues. Identifier-free `notifications.delivery` telemetry reports accepted, skipped, expired and failed attempts.

No push receipt marks a viewing or wishlist mutation as synced. Push is a hint to reopen the app, not a background-sync mechanism. OS notification history and an already accepted push cannot be retracted after leaving or disabling notifications.

The push worker runs every five minutes, scanning up to 25 identities and attempting up to 20 device sends per run. This is a scan interval, not a delivery deadline: cursor rotation, backlog, and retries can delay individual alerts beyond five minutes. If a device registration changes during delivery, the worker retries against the latest registration rather than sending against stale consent.

## Provisioning

Provision one Azure Notification Hubs namespace/hub separately from the existing minimal app infrastructure. Direct sends use the hub's APNs and **FCM v1** platform credentials; no registration tags, public broadcasts or hub SDK are exposed to clients.

### iOS / APNs

1. Enable Push Notifications for `com.refractored.theaterlog` in the Apple developer portal and refresh provisioning profiles. The checked-in entitlement uses `$(APS_ENVIRONMENT)` (`development` for Debug, `production` for Release).
2. Configure the hub's Apple credentials with an APNs signing key (`.p8`), key ID, team ID and bundle ID, or an appropriate certificate. Keep the key/certificate private.
3. Match hub APNs mode to the installed build: sandbox for development, production for TestFlight/App Store. Use separate hubs/backends when testing both environments; never send a development token through the production hub.
4. Archive/sign with an entitled profile. A simulator/core build cannot validate APNs delivery.

### Android / FCM v1

1. Create a Firebase Android app for `com.refractored.theaterlog`. Supply its `google-services.json` at `maui/TheaterLog.App/Platforms/Android/google-services.json` locally/through CI (ignored by git), or use `-p:TheaterLogGoogleServicesJson=/path/to/google-services.json`. Builds without it remain usable but explain that push is not configured when opt-in is requested.
2. Configure the hub with Firebase project ID, service-account client email and private key for **FCM v1**. Keep service-account JSON/private keys out of the app and repository.
3. Set `ANDROID_FIREBASE_CONFIG` to the base64-encoded **client** `google-services.json` for the Android signing workflow. Without it, signing still works but the build explains that push is unavailable. This is Firebase client configuration, not the server service-account key.
4. On Android 13+, request notification permission only after an explicit switch action. Earlier versions still require the app's explicit circle opt-in. Firebase messaging auto-initialization stays disabled; token retrieval occurs only after explicit opt-in. No Firebase Analytics SDK is added.

Do not enable production delivery until both credentials and the relevant signed native builds are ready.

## Release verification

Use three disposable identities in one circle on real devices (plus an outsider). Verify all four event types independently, default-off, denied OS permission, self-exclusion, private logs, edits, redundant wishlist saves, reply retries/deletion, reaction changes/removal, exact mutation replay, offline save/reconnect, token rotation, recovery/switch, leave/removal/rejoin, circle deletion, opt-out and expiry. Confirm personalized preview copy, including the reply wording and the emoji visible only to the log owner, and verify that tapping opens Circle. Interrupt delivery/checkpointing to verify retries do not lose an event, while allowing the documented rare duplicate.

Verify the intro after joining and on a fresh install recovered into an existing circle. Check that dismissal survives relaunch, already selected alerts are left unchanged, permission is requested only after tapping Enable, and demo mode, disabled server push, and an Android build without Firebase all skip the intro.

Join a second circle and enable different alert kinds in each. Verify delivery from the inactive circle and that tapping it switches to that circle with the **Switched to** notice, then leave and rejoin it. The old alert must not switch to the new membership, and the other circle's opt-ins must still work.
