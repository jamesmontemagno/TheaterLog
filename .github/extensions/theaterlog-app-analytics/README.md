# TheaterLog App Analytics

This workspace Copilot canvas reads aggregate TheaterLog backend activity from Azure Monitor and current record totals from Azure Table Storage. It does not count active users or sessions, measure unsynced offline use, or collect new telemetry.

## Setup

1. Install Azure CLI on the machine that runs the Copilot session and sign in with `az login`. This canvas supports Azure public cloud. It does not install any Azure CLI extensions, change your default subscription, or ask for an API key.
2. Open **TheaterLog App Analytics** in the current TheaterLog workspace (or ask Copilot to open it). Choose **Choose Azure resource**, select a subscription, and pick its Application Insights component. The infrastructure names it `<appName>-insights`, in the deployed function app's resource group. Verify the deployment before selecting it; production is not preselected.
3. Select **Use this resource**. The canvas queries the component in resource context; you don't need to select its linked Log Analytics workspace separately. Use **Change** or **Forget** to edit the private selection.
4. Separately, choose **Choose Storage account** and select the account containing your deployment's `TheaterLog` table. Use Azure **Reader** (or equivalent) for resource discovery and **Storage Table Data Reader** scoped to the table where possible. No storage keys or write access are needed. Use **Count records** to repeat a scan.

Your account needs read access to list subscriptions and Application Insights components, plus permission to query custom events under the linked workspace's [access mode and RBAC settings](https://learn.microsoft.com/azure/azure-monitor/logs/manage-access). The same events appear as `customEvents` in Application Insights resource context and `AppEvents` in workspace context. Resource visibility alone does not guarantee log access. If discovery or queries fail, check your CLI login, permission assignments, and network access on the machine running the extension. If Azure reports no events despite known usage, also check ingestion and the linked workspace in the Azure portal.

## Reading the dashboard

- Select a rolling **24-hour**, **7-day**, or **30-day** window. Trends are grouped in UTC by hour for 24 hours and by day otherwise; boundary buckets can be partial. Each summary figure compares against the preceding window of the same length; rising errors are highlighted.
- **Requests** count the existing `theaterlog.request` events (weighted by `itemCount` when Azure samples them). Some upstream and notification-delivery operations emit events too, so the total is not a count of distinct app interactions.
- The trend chart stacks non-error responses, 4xx, and 5xx per bucket. **By feature area** groups operations into accounts, diary and sync, movies, circles, reactions and replies, wishlists, and notifications. **Status codes** lists each recorded HTTP status. The **Operations** table shows each operation's share, error counts, and error rate (5% or higher is highlighted). Activity only reflects events that the backend emits and sends to Application Insights.
- **Your data today** counts registered accounts, existing circles (including owner-only circles), and non-deleted synced viewing logs. **Accounts with logs** counts accounts with at least one such log; the median uses only those accounts. **Accounts in circles** counts each account once across all rosters, including owners. **Circles with 2+ members** requires at least two distinct registered accounts. Accounts with logs and accounts in circles can overlap.
- **Include automated test accounts** is off by default. The number beside it shows how many accounts are tagged. Switching views uses the same scan and never filters API activity. By default, test-only circles disappear and mixed circles count only untagged members. Shared activity excludes tagged log owners and tagged authors.
- **Inactive accounts** have no synced logs, no current circle membership, and no registered push device. This describes current records, not time since last use. Inactivity alone never marks an account as a test.
- **Shared activity** counts reactions and replies on shared visits, movies on circle wishlists, and push-registered devices. **Logs per account** groups accounts by how many logs they have. Records belonging to accounts already removed from the directory are excluded even if their cleanup is still running. These totals ignore the activity time range, don't count active users, and aren't a transactional snapshot. Counting scans the table and may incur Azure read costs, so it runs only on request.

Deploy the API before releasing the updated apps. New accounts created in [Firebase Test Lab](https://firebase.google.com/docs/test-lab/android/android-studio#modify_instrumented_test_behavior_for_test_lab) (`firebase.test.lab` is `true`), on Android devices detected as virtual, or in the iOS Simulator send `automatedTest: true`. This includes manual signups in emulators and simulators. The tag stays with the account through recovery. Older accounts remain included; the canvas never guesses from dates or names.

Selections are stored separately per workspace under `extension-data/theaterlog-app-analytics/` in Copilot home. They are not committed or synced by the extension. The canvas does not persist credentials, raw events, or query results. Table queries read keys and the optional `AutomatedTest` and `CommentAuthorId` columns, except for circle rows, whose JSON contains the roster alongside names and invite data. The extension uses member IDs in memory and sends only aggregate totals to the browser. The agent action `get_status` reports only whether an Application Insights component has been selected.

The deployed Functions worker uses the system-assigned managed identity when `APPLICATIONINSIGHTS_AUTHENTICATION_STRING=Authorization=AAD`. To confirm ingestion after deployment, make a known API request, allow time for ingestion, then check `customEvents` for `theaterlog.request` on the deployed component.

## Development

Run `node --check extension.mjs` and `node --test tests/analytics.test.mjs` from this directory. After changes, reload Copilot extensions, open `theaterlog-app-analytics`, invoke `get_status`, and reopen the same instance.
