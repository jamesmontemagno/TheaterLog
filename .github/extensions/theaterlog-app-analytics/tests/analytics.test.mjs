import assert from "node:assert/strict";
import { mkdtemp, readdir, readFile, rm, writeFile } from "node:fs/promises";
import { get } from "node:http";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { test } from "node:test";
import { createAzure, resourceFromId, storageAccountFromId } from "../analytics.mjs";
import { startServer } from "../server.mjs";
import { createStore } from "../storage.mjs";
import { createTableData } from "../tables.mjs";

const subscription = "00000000-0000-0000-0000-000000000001";
const id = `/subscriptions/${subscription}/resourceGroups/test-group/providers/Microsoft.Insights/components/test-insights`;
const storageId = `/subscriptions/${subscription}/resourceGroups/test-group/providers/Microsoft.Storage/storageAccounts/teststorage`;
const now = Date.parse("2026-01-02T12:30:00Z");
const table = rows => ({
    tables: [{
        name: "PrimaryResult",
        columns: ["Operation", "Bucket", "ServerErrors", "Events", "ClientErrors"].map(name => ({ name })),
        rows,
    }],
});
const statusTable = rows => ({
    tables: [{ name: "PrimaryResult", columns: ["Status", "Period", "Events"].map(name => ({ name })), rows }],
});
const isStatusQuery = options => JSON.parse(options.body).query.includes("Period = ");
const idFor = n => `00000000-0000-0000-0000-${String(n).padStart(12, "0")}`;
const membershipFor = id => `11111111${id.slice(8)}`;
const circle = (n, ...ids) => ({
    RowKey: `g_${idFor(n)}`,
    Json: JSON.stringify({ joinCode: "private", members: ids.map(identityId => ({ identityId, membershipId: membershipFor(identityId) })) }),
});
// A share-index row: the owner's visit shared in a circle under a membership incarnation.
const shared = (owner, circleId, viewing, membership = membershipFor(owner)) =>
    ({ PartitionKey: owner, RowKey: `s_${circleId}_${membership}_${"2".repeat(19)}_${viewing}_${owner}` });
const navigate = (url, headers) => new Promise((resolve, reject) => {
    get(url, { headers }, response => {
        response.resume();
        resolve(response.statusCode);
    }).on("error", reject);
});

test("discovers public-cloud subscriptions, validates IDs and lists only matching components", async () => {
    const calls = [];
    const unicode = `/subscriptions/${subscription}/resourceGroups/Équipe_(prod)/providers/Microsoft.Insights/components/Billing (prod)`;
    let listed = [{ id }, { id: unicode }, { id: `/subscriptions/${subscription}/resourceGroups/test-group/providers/Microsoft.Insights/components/trailing.` }];
    const azure = createAzure({ cli: async args => {
        calls.push(args);
        return args[0] === "account" ? [
            { id: subscription, name: "Test", state: "Enabled", cloudName: "AzureCloud" },
            { state: "Enabled", cloudName: "AzureUSGovernment" },
            { state: "Disabled", cloudName: "AzureCloud" },
        ] : listed;
    } });
    assert.deepEqual(await azure.subscriptions(), [{ id: subscription, name: "Test" }]);
    await assert.rejects(azure.resources("not-a-subscription & echo"), { code: "invalid_input" });
    assert.deepEqual(await azure.resources(subscription), [
        { subscription, id: unicode, group: "Équipe_(prod)", name: "Billing (prod)" },
        { subscription, id, group: "test-group", name: "test-insights" },
    ]);
    assert.equal(calls.length, 2);
    assert.deepEqual(calls[1], ["resource", "list", "--subscription", subscription, "--resource-type", "Microsoft.Insights/components"]);
    assert.equal(storageAccountFromId(storageId.replace("test-group", "Équipe_(prod)"))?.group, "Équipe_(prod)");
    listed = [{ id }, { id: id.replace(subscription, idFor(9)) }];
    await assert.rejects(azure.resources(subscription), { code: "azure_response" });
});

test("sends resource-scoped, weighted queries and rolls up UTC windows, feature areas, statuses, and the previous period", async () => {
    const azure = createAzure({
        clock: () => now,
        cli: async args => {
            assert.deepEqual(args, ["account", "get-access-token", "--subscription", subscription, "--scope", "https://api.loganalytics.io/.default"]);
            return { accessToken: "test.token" };
        },
        fetcher: async (url, options) => {
            assert.equal(url, `https://api.loganalytics.azure.com/v1${id}/query`);
            assert.equal(options.headers.Authorization, "Bearer test.token");
            assert.equal(options.redirect, "error");
            const { query, timespan } = JSON.parse(options.body);
            assert.match(query, /^customEvents\n/);
            assert.match(query, /name == "theaterlog.request".*cloud_RoleName == "TheaterLog"/);
            assert.match(query, /coalesce\(itemCount, 1\)/);
            if (isStatusQuery(options)) {
                assert.equal(timespan, "2025-12-31T12:30:00.000Z/2026-01-02T12:30:00.000Z");
                assert.match(query, /timestamp >= datetime\(2026-01-01T12:30:00.000Z\), "current", "previous"/);
                return Response.json(statusTable([
                    [200, "current", 5], [409, "current", 2], [503, "current", 2],
                    [200, "previous", 4], [404, "previous", 1], [500, "previous", 3],
                ]));
            }
            assert.equal(timespan, "2026-01-01T12:30:00.000Z/2026-01-02T12:30:00.000Z");
            assert.match(query, /sum\(Weight\)/);
            return Response.json(table([
                ["groups.feed", "2026-01-01T12:00:00Z", 0, 4, 1],
                ["groups.feed", "2026-01-02T12:00:00Z", 2, 3, 0],
                ["viewings.put", "2026-01-02T12:00:00Z", 0, 2, 1],
                ["groups.react", "2026-01-02T12:00:00Z", 0, 1, 0],
            ]));
        },
    });
    const result = await azure.usage(id, 1);
    assert.deepEqual(result.totals, { events: 10, clientErrors: 2, serverErrors: 2 });
    assert.deepEqual(result.operations, [
        { operation: "groups.feed", events: 7, clientErrors: 1, serverErrors: 2 },
        { operation: "viewings.put", events: 2, clientErrors: 1, serverErrors: 0 },
        { operation: "groups.react", events: 1, clientErrors: 0, serverErrors: 0 },
    ]);
    assert.deepEqual(result.areas.map(({ area, events }) => [area, events]), [["Circles", 7], ["Diary and sync", 2], ["Reactions and replies", 1]]);
    assert.deepEqual(result.statuses, [{ status: 200, events: 5 }, { status: 409, events: 2 }, { status: 503, events: 2 }]);
    assert.deepEqual(result.previous, { events: 8, clientErrors: 1, serverErrors: 3 });
    assert.equal(result.trend.length, 25);
    assert.deepEqual(result.trend.at(-1), { at: "2026-01-02T12:00:00.000Z", events: 6, clientErrors: 1, serverErrors: 2 });
    assert.equal(result.trend[1].events, 0);
});

test("distinguishes no data from partial, forbidden, and invalid Azure responses", async () => {
    let respond;
    const azure = createAzure({ clock: () => now, cli: async () => ({ accessToken: "token" }), fetcher: async (_url, options) => respond(options) });
    const withStatuses = main => options => isStatusQuery(options) ? Response.json(statusTable([])) : main();
    respond = withStatuses(() => Response.json(table([])));
    const result = await azure.usage(id, 30);
    assert.deepEqual(result.totals, { events: 0, clientErrors: 0, serverErrors: 0 });
    assert.deepEqual(result.previous, { events: 0, clientErrors: 0, serverErrors: 0 });
    assert.equal(result.trend.length, 31);
    respond = withStatuses(() => Response.json({ ...table([]), error: { code: "PartialError" } }));
    await assert.rejects(azure.usage(id, 7), { code: "partial_query" });
    respond = withStatuses(() => Response.json({ ...table([]), permissions: { dataSources: [{ denyTables: ["Tables.AppEvents"] }] } }));
    await assert.rejects(azure.usage(id, 7), { code: "azure_forbidden" });
    respond = () => new Response(null, { status: 403 });
    await assert.rejects(azure.usage(id, 7), { code: "azure_forbidden" });
    respond = withStatuses(() => Response.json(table([["groups.feed", "2026-01-02T00:00:00Z", 0, 2, 3]])));
    await assert.rejects(azure.usage(id, 7), { code: "azure_response" });
    respond = options => isStatusQuery(options) ? Response.json(statusTable([[200, "later", 1]])) : Response.json(table([]));
    await assert.rejects(azure.usage(id, 7), { code: "azure_response" });
});

test("private selections survive a new store, are isolated per workspace, and never overwrite corrupt data", async t => {
    const home = await mkdtemp(join(tmpdir(), "theaterlog-analytics-"));
    t.after(() => rm(home, { recursive: true, force: true }));
    const store = createStore("workspace-a", home);
    assert.equal(await store.read(), null);
    await store.write(id);
    assert.equal(await createStore("workspace-a", home).read(), id);
    assert.equal(await createStore("workspace-b", home).read(), null);
    await store.write(null);
    assert.equal(await store.read(), null);
    const directory = join(home, "extension-data", "theaterlog-app-analytics");
    const [filename] = await readdir(directory);
    const file = join(directory, filename);
    await writeFile(file, "{}");
    await assert.rejects(store.read(), { code: "storage_invalid" });
    await assert.rejects(store.write(id), { code: "storage_invalid" });
    assert.equal(await readFile(file, "utf8"), "{}");
});

test("loopback API rejects forged and invalid requests and retains explicit selection on reopen", async t => {
    let selected = null;
    let selectedStorage = null;
    const queries = [];
    const server = await startServer({
        report() {},
        store: { read: async () => selected, write: async value => { selected = value; } },
        tableStore: { read: async () => selectedStorage, write: async value => { selectedStorage = value; } },
        tableData: async account => {
            assert.equal(account, storageId);
            return { circles: 1, accounts: 2, logs: 3 };
        },
        azure: {
            subscriptions: async () => [{ id: subscription, name: "Test" }],
            resources: async (_subscription, kind) => [kind === "storage" ? storageAccountFromId(storageId) : resourceFromId(id)],
            usage: async (...args) => { queries.push(args); return { totals: { events: 3 } }; },
        },
    });
    t.after(server.close);
    const getNonce = async () => {
        const page = await fetch(`${server.url}/?scoutTheme=dark`);
        assert.equal(page.status, 200);
        const html = await page.text();
        assert.match(html, /data-theme="dark"/);
        return html.match(/name="analytics-nonce" content="([0-9a-f]{64})"/)[1];
    };
    const nonce = await getNonce();
    const iframe = { "Sec-Fetch-Site": "cross-site", "Sec-Fetch-Mode": "navigate", "Sec-Fetch-Dest": "iframe" };
    assert.equal(await navigate(`${server.url}/?scoutTheme=dark`, iframe), 200);
    assert.equal(await navigate(`${server.url}/`, { ...iframe, Host: "localhost" }), 403);
    assert.equal(await navigate(`${server.url}/`, { ...iframe, "Sec-Fetch-Mode": "cors" }), 403);
    assert.equal(await navigate(`${server.url}/app.mjs`, { ...iframe, "Sec-Fetch-Mode": "no-cors", "Sec-Fetch-Dest": "script" }), 403);
    const post = (path, input, headers) => fetch(`${server.url}/api/${path}`, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Analytics-Nonce": nonce, ...headers },
        body: JSON.stringify(input),
    });
    assert.equal((await post("state", {}, { "Sec-Fetch-Site": "cross-site" })).status, 403);
    assert.equal((await post("select", { id }, { Origin: "https://example.invalid" })).status, 403);
    assert.equal((await post("select", { id }, { "X-Analytics-Nonce": "" })).status, 403);
    assert.equal((await post("select", { id })).status, 400);
    assert.equal((await post("usage", { days: 7 })).status, 400);
    assert.equal((await post("subscriptions", {})).status, 200);
    assert.equal((await post("resources", { subscription })).status, 200);
    assert.equal((await post("select", { id })).status, 200);
    assert.equal(await getNonce(), nonce);
    assert.deepEqual(await (await post("state", {})).json(), { resource: resourceFromId(id) });
    assert.equal((await post("usage", { days: "7" })).status, 400);
    assert.equal((await post("usage", { days: 7, query: "anything" })).status, 400);
    assert.equal((await post("usage", { days: 7 })).status, 200);
    assert.deepEqual(queries, [[id, 7]]);
    assert.equal((await post("storage-select", { id: storageId })).status, 400);
    assert.equal((await post("totals", {})).status, 400);
    assert.equal((await post("storage-accounts", { subscription })).status, 200);
    assert.equal((await post("storage-select", { id: storageId })).status, 200);
    assert.deepEqual(await (await post("totals", {})).json(), { circles: 1, accounts: 2, logs: 3 });
    assert.equal((await post("select", { id: null })).status, 200);
    assert.deepEqual(await (await post("state", {})).json(), { resource: null });
    assert.deepEqual(await (await post("storage-state", {})).json(), { resource: storageAccountFromId(storageId) });
});

test("table totals follow continuation pages, read JSON only for circles, and skip accounts being purged", async () => {
    const active = "00000000-0000-0000-0000-000000000002";
    const quiet = "00000000-0000-0000-0000-000000000004";
    const removed = "00000000-0000-0000-0000-000000000003";
    const group = "00000000-0000-0000-0000-000000000005";
    const visit = "00000000-0000-0000-0000-000000000006";
    const calls = [];
    const read = createTableData({
        token: async (...args) => {
            assert.deepEqual(args, [subscription, "https://storage.azure.com/.default"]);
            return "token";
        },
        fetcher: async (url, options) => {
            assert.equal(url.origin + url.pathname, "https://teststorage.table.core.windows.net/TheaterLog()");
            assert.equal(options.redirect, "error");
            assert.equal(options.headers.Authorization, "Bearer token");
            calls.push(new URLSearchParams(url.searchParams));
            switch (calls.length) {
                case 1: return Response.json({ value: [
                    { RowKey: `i_${active}` }, { RowKey: `i_${quiet}` },
                    { RowKey: `pd_${active}_hash_with_underscores` }, { RowKey: `pd_${removed}_hash` },
                ] });
                case 2: return Response.json({ value: [{
                    RowKey: `g_${group}`, Json: JSON.stringify({ members: [active, removed].map(identityId => ({ identityId, membershipId: membershipFor(identityId) })) }),
                }] });
                case 3: return Response.json({ value: [] }, {
                    headers: { "x-ms-continuation-nextpartitionkey": "continuation+&", "x-ms-continuation-nextrowkey": "row" },
                });
                default: return Response.json({ value: [
                    { PartitionKey: active, RowKey: `c_${visit}_${idFor(7)}` },
                    { PartitionKey: active, RowKey: "d_one" }, { PartitionKey: active, RowKey: "d_two" }, { PartitionKey: removed, RowKey: "d_three" },
                    { PartitionKey: active, RowKey: `k_${visit}_${removed}` },
                    shared(active, group, visit),
                    { PartitionKey: active, RowKey: `w_${group}_${membershipFor(active)}_a_0000000042` },
                    { PartitionKey: active, RowKey: `w_${group}_${membershipFor(active)}_s_0000000042` },
                    { PartitionKey: "throttle", RowKey: "c_unrelated" },
                ] });
            }
        },
    });
    const { checkedAt, distribution, automatedAccounts, includingAutomated, ...totals } = await read(storageId);
    assert.ok(Date.parse(checkedAt));
    assert.equal(automatedAccounts, 0);
    assert.deepEqual(includingAutomated, { ...totals, distribution });
    assert.deepEqual(totals, {
        accounts: 2, circles: 1, logs: 2, accountsWithLogs: 1, medianLogs: 2,
        accountsInCircles: 1, multiMemberCircles: 0, inactiveAccounts: 1,
        reactions: 0, replies: 1, wishlist: 1, pushDevices: 1,
    });
    assert.deepEqual(distribution.map(bucket => bucket.accounts), [1, 1, 0, 0, 0, 0]);
    assert.equal(calls[0].get("$select"), "RowKey,AutomatedTest");
    assert.match(calls[0].get("$filter"), /PartitionKey eq 'directory'.*RowKey ge 'i_'.*RowKey ge 'pd_'/);
    assert.equal(calls[1].get("$select"), "RowKey,Json");
    assert.equal(calls[1].get("$filter"), "PartitionKey eq 'directory' and (RowKey ge 'g_' and RowKey lt 'g`')");
    assert.equal(calls[2].get("$select"), "PartitionKey,RowKey,CommentAuthorId,AuthorMembershipId,GroupId,OwnerMembershipId");
    assert.match(calls[2].get("$filter"), /RowKey ge 'c_'.*RowKey ge 'd_'.*RowKey ge 'k_'.*RowKey ge 's_'.*RowKey ge 'w_'/);
    assert.equal(calls[3].get("$filter"), calls[2].get("$filter"));
    assert.equal(calls[3].get("NextPartitionKey"), "continuation+&");
    assert.equal(calls[3].get("NextRowKey"), "row");
    await assert.rejects(read(id), { code: "invalid_input" });
});

test("counts shared activity only under live circle and membership incarnations, and each wishlist movie once per circle", async () => {
    const [owner, member, departed, bot] = [1, 2, 3, 4].map(idFor);
    const group = idFor(20);
    const deleted = idFor(21);
    const [live, unshared, privateVisit, inDeleted, legacy, older, reshared] = [31, 32, 33, 34, 35, 36, 37].map(idFor);
    const retired = idFor(90);
    const by = (author, ownerMembership = membershipFor(owner), circleId = group) =>
        ({ AuthorMembershipId: author, GroupId: circleId, OwnerMembershipId: ownerMembership });
    const wish = (account, movie, circleId = group, membership = membershipFor(account)) =>
        ({ PartitionKey: account, RowKey: `w_${circleId}_${membership}_a_${String(movie).padStart(10, "0")}` });
    const pages = [
        [owner, member, departed].map(id => ({ RowKey: `i_${id}` })).concat({ RowKey: `i_${bot}`, AutomatedTest: true }),
        [circle(20, owner, member, bot)],
        [
            { PartitionKey: owner, RowKey: `c_${live}_${idFor(41)}`, CommentAuthorId: member, ...by(membershipFor(member)) },
            { PartitionKey: owner, RowKey: `c_${live}_${idFor(42)}`, CommentAuthorId: owner, ...by(membershipFor(owner)) },
            { PartitionKey: owner, RowKey: `c_${live}_${idFor(43)}`, CommentAuthorId: departed, ...by(membershipFor(departed)) },
            { PartitionKey: owner, RowKey: `c_${unshared}_${idFor(44)}`, CommentAuthorId: member, ...by(membershipFor(member), retired) },
            { PartitionKey: owner, RowKey: `k_${live}_${member}`, ...by(membershipFor(member)) },
            { PartitionKey: owner, RowKey: `k_${live}_${departed}`, ...by(membershipFor(departed)) },
            { PartitionKey: owner, RowKey: `k_${live}_${bot}`, ...by(membershipFor(bot)) },
            { PartitionKey: owner, RowKey: `k_${unshared}_${member}`, ...by(membershipFor(member), retired) },
            { PartitionKey: owner, RowKey: `k_${privateVisit}_${member}`, ...by(membershipFor(member)) },
            { PartitionKey: owner, RowKey: `k_${inDeleted}_${member}`, ...by(membershipFor(member), membershipFor(owner), deleted) },
            { PartitionKey: owner, RowKey: `k_${legacy}_${member}` },
            { PartitionKey: owner, RowKey: `k_${older}_${member}`, ...by(retired) },
            { PartitionKey: owner, RowKey: `k_${reshared}_${member}`, ...by(membershipFor(member), retired) },
            // After unshare-all, the visit's old share row has a retired incarnation.
            shared(owner, group, live), shared(owner, group, unshared, retired), shared(owner, deleted, inDeleted),
            shared(owner, group, legacy), shared(owner, group, older), shared(owner, group, reshared),
            wish(owner, 42), wish(member, 42), wish(bot, 42), wish(bot, 45), wish(member, 43, group, retired),
            wish(departed, 44, group, membershipFor(departed)), wish(owner, 46, deleted),
        ],
    ];
    const read = createTableData({ token: async () => "token", fetcher: async () => Response.json({ value: pages.shift() }) });
    const { includingAutomated, ...standard } = await read(storageId);
    assert.deepEqual([standard.reactions, standard.replies, standard.wishlist], [2, 2, 1]);
    assert.deepEqual([includingAutomated.reactions, includingAutomated.replies, includingAutomated.wishlist], [3, 2, 2]);
});

test("counts distinct accounts across rosters and excludes log-only, circle-only and push-only accounts from inactivity", async () => {
    const [owner, guest, logger, push, inactive] = [1, 2, 3, 4, 5].map(idFor);
    const pages = [
        [...[owner, guest, logger, push, inactive].map(id => ({ RowKey: `i_${id}` })),
            { RowKey: `pd_${push}_one` }, { RowKey: `pd_${push}_two` }],
        [circle(6, owner), circle(7, owner, guest), circle(8, guest, guest)],
        [{ PartitionKey: logger, RowKey: "d_one" }],
    ];
    const read = createTableData({ token: async () => "token", fetcher: async () => Response.json({ value: pages.shift() }) });
    const totals = await read(storageId);
    assert.equal(totals.accountsInCircles, 2);
    assert.equal(totals.circles, 3);
    assert.equal(totals.multiMemberCircles, 1);
    assert.equal(totals.inactiveAccounts, 1);
    assert.equal(totals.pushDevices, 2);
    assert.doesNotMatch(JSON.stringify(totals), /private|00000000-/);
});

test("one scan excludes test accounts by default and restores all their activity in the inclusive view", async () => {
    const [owner, bot, idleBot, idle] = [1, 2, 3, 4].map(idFor);
    const pages = [
        [
            { RowKey: `i_${owner}`, AutomatedTest: false }, { RowKey: `i_${idle}` },
            { RowKey: `i_${bot}`, AutomatedTest: true }, { RowKey: `i_${idleBot}`, AutomatedTest: true },
            { RowKey: `pd_${bot}_device` },
        ],
        [circle(5, bot), circle(6, bot, owner)],
        [
            { PartitionKey: owner, RowKey: "d_one" },
            ...Array.from({ length: 7 }, (_, i) => ({ PartitionKey: bot, RowKey: `d_${i}` })),
            { PartitionKey: bot, RowKey: `w_${idFor(6)}_${membershipFor(bot)}_a_0000000042` },
            { PartitionKey: bot, RowKey: `k_${idFor(8)}_${owner}` },
            { PartitionKey: owner, RowKey: `k_${idFor(9)}_${bot}` },
            { PartitionKey: owner, RowKey: `c_${idFor(9)}_${idFor(10)}`, CommentAuthorId: bot },
            { PartitionKey: owner, RowKey: `c_${idFor(9)}_${idFor(11)}` },
            shared(bot, idFor(6), idFor(8)), shared(owner, idFor(6), idFor(9)),
        ],
    ];
    const read = createTableData({ token: async () => "token", fetcher: async () => Response.json({ value: pages.shift() }) });
    const { checkedAt, automatedAccounts, includingAutomated, distribution, ...standard } = await read(storageId);
    assert.equal(automatedAccounts, 2);
    assert.deepEqual(standard, {
        accounts: 2, logs: 1, accountsWithLogs: 1, medianLogs: 1, inactiveAccounts: 1,
        circles: 1, multiMemberCircles: 0, accountsInCircles: 1, pushDevices: 0, wishlist: 0, reactions: 0, replies: 1,
    });
    const { distribution: allBuckets, ...all } = includingAutomated;
    assert.deepEqual(all, {
        accounts: 4, logs: 8, accountsWithLogs: 2, medianLogs: 4, inactiveAccounts: 2,
        circles: 2, multiMemberCircles: 1, accountsInCircles: 2, pushDevices: 1, wishlist: 1, reactions: 2, replies: 2,
    });
    assert.deepEqual(distribution.map(bucket => bucket.accounts), [1, 1, 0, 0, 0, 0]);
    assert.deepEqual(allBuckets.map(bucket => bucket.accounts), [2, 1, 1, 0, 0, 0]);
});

test("invalid rosters fail the scan without exposing circle data or reporting false inactivity", async () => {
    for (const Json of ["private", "{}", '{"members":[{"identityId":"private"}]}', `{"members":[{"identityId":"${subscription}"}]}`]) {
        const read = createTableData({
            token: async () => "token",
            fetcher: async url => Response.json({ value: {
                "RowKey,AutomatedTest": [{ RowKey: `i_${subscription}` }],
                "RowKey,Json": [{ RowKey: `g_${subscription}`, Json }],
            }[url.searchParams.get("$select")] ?? [] }),
        });
        await assert.rejects(read(storageId), { code: "storage_response", message: "Azure Table Storage returned an unexpected response." });
    }
});

test("table query fails explicitly instead of returning partial totals when Azure denies access", async () => {
    const read = createTableData({ token: async () => "token", fetcher: async () => new Response(null, { status: 403 }) });
    await assert.rejects(read(storageId), { code: "table_forbidden" });
});
