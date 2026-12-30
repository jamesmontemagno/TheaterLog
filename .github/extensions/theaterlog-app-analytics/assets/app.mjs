const byId = id => document.getElementById(id);
const controls = byId("controls");
const subscriptions = byId("subscriptions");
const resources = byId("resources");
const filter = byId("filter");
const useResource = byId("use");
const picker = byId("picker");
const dashboard = byId("dashboard");
const storageDashboard = byId("storage-dashboard");
const includeAutomated = byId("include-automated");
const status = byId("status");
const error = byId("error");
const nonce = document.querySelector('meta[name="analytics-nonce"]').content;
const number = new Intl.NumberFormat();
const compact = new Intl.NumberFormat(undefined, { notation: "compact", maximumFractionDigits: 1 });
const percent = new Intl.NumberFormat(undefined, { style: "percent", maximumFractionDigits: 1 });
const utc = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit", timeZone: "UTC" });
const utcDay = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", timeZone: "UTC" });
const utcHour = new Intl.DateTimeFormat(undefined, { hour: "2-digit", minute: "2-digit", timeZone: "UTC" });
const periods = { 1: "previous 24 hours", 7: "previous 7 days", 30: "previous 30 days" };
const reasons = {
    200: "OK", 201: "Created", 202: "Accepted", 204: "No Content", 304: "Not Modified", 400: "Bad Request",
    401: "Unauthorized", 403: "Forbidden", 404: "Not Found", 409: "Conflict", 410: "Gone", 413: "Payload Too Large",
    415: "Unsupported Media Type", 429: "Too Many Requests", 500: "Internal Server Error", 502: "Bad Gateway",
    503: "Service Unavailable", 504: "Gateway Timeout",
};
const svgNs = "http://www.w3.org/2000/svg";
let candidates = [];
let pickingStorage = false;
let storageSnapshot;

async function api(action, input = {}) {
    const response = await fetch(`/api/${action}`, {
        method: "POST",
        headers: { "Content-Type": "application/json", "X-Analytics-Nonce": nonce },
        body: JSON.stringify(input),
    });
    const result = await response.json();
    if (!response.ok) throw new Error(result.error);
    return result;
}

async function run(message, work) {
    const focused = document.activeElement;
    controls.disabled = true;
    document.body.setAttribute("aria-busy", "true");
    error.hidden = true;
    status.textContent = message;
    let focus;
    try {
        focus = await work();
    } catch (failure) {
        status.textContent = "";
        error.textContent = failure.message;
        error.hidden = false;
    } finally {
        controls.disabled = false;
        document.body.removeAttribute("aria-busy");
        if (focus) focus.focus();
        else if (controls.contains(focused) && document.activeElement === document.body) focused.focus();
    }
}

const element = (tag, className, text) => {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
};
const share = (value, total) => total ? value / total : 0;
const selectedDays = () => Number(document.querySelector('input[name="days"]:checked').value);

function source(resource) {
    byId("source").textContent = resource ? `${resource.name} · ${resource.group}` : "Not connected. Choose the Application Insights component for your deployment.";
    byId("browse").textContent = resource ? "Change" : "Choose Azure resource";
    for (const id of ["clear", "range", "refresh"]) byId(id).hidden = !resource;
    if (!resource) dashboard.hidden = true;
}

function storageSource(resource) {
    byId("storage-source").textContent = resource ? `${resource.name} · ${resource.group}` : "Not connected. Choose the Storage account that holds the TheaterLog table.";
    byId("storage-browse").textContent = resource ? "Change" : "Choose Storage account";
    for (const id of ["storage-clear", "storage-refresh"]) byId(id).hidden = !resource;
    storageDashboard.hidden = true;
    storageSnapshot = undefined;
    includeAutomated.checked = false;
}

function renderResources() {
    const selection = resources.value;
    const term = filter.value.trim().toLowerCase();
    const matching = candidates.filter(({ name, group }) => `${name} ${group}`.toLowerCase().includes(term));
    resources.replaceChildren(new Option(matching.length ? "Choose a resource" : "No matching resources", ""),
        ...matching.map(({ id, name, group }) => new Option(`${name} / ${group}`, id)));
    if (matching.some(item => item.id === selection)) resources.value = selection;
    resources.disabled = matching.length === 0;
    useResource.disabled = !resources.value;
}

// Change against the preceding period. Rising errors are flagged; everything else stays neutral.
function change(current, previous, days, { points = false, worseWhenUp = false } = {}) {
    const suffix = ` vs ${periods[days]}`;
    if (points) {
        const difference = (current - previous) * 100;
        if (Math.abs(difference) < 0.05) return { text: `No change${suffix}` };
        return { text: `${difference > 0 ? "+" : "−"}${Math.abs(difference).toFixed(1)} pts${suffix}`, tone: worseWhenUp && difference > 0 ? "worse" : "" };
    }
    if (!previous) return { text: current ? `None in the ${periods[days]}` : `No change${suffix}` };
    const ratio = (current - previous) / previous;
    if (Math.abs(ratio) < 0.0005) return { text: `No change${suffix}` };
    return { text: `${ratio > 0 ? "+" : "−"}${percent.format(Math.abs(ratio))}${suffix}`, tone: worseWhenUp && ratio > 0 ? "worse" : "" };
}

function stats(target, items) {
    byId(target).replaceChildren(...items.map(({ label, value, note }) => {
        const group = element("div", "stat");
        group.append(element("dt", "", label), element("dd", "stat-value", value));
        if (note) {
            const detail = element("dd", `stat-note ${note.tone ?? ""}`.trim(), note.text);
            group.append(detail);
        }
        return group;
    }));
}

function niceCeiling(value) {
    if (value <= 4) return 4;
    const magnitude = 10 ** Math.floor(Math.log10(value));
    return [1, 2, 2.5, 5, 10].map(step => step * magnitude).find(step => step >= value);
}

function renderTrend(trend, days) {
    const ceiling = niceCeiling(Math.max(...trend.map(point => point.events)));
    const width = trend.length * 10;
    const svg = document.createElementNS(svgNs, "svg");
    svg.setAttribute("viewBox", `0 0 ${width} 100`);
    svg.setAttribute("preserveAspectRatio", "none");
    for (const y of [0, 50, 100]) {
        const line = document.createElementNS(svgNs, "line");
        Object.entries({ x1: 0, x2: width, y1: y, y2: y, class: y === 100 ? "baseline" : "grid", "vector-effect": "non-scaling-stroke" })
            .forEach(([key, value]) => line.setAttribute(key, value));
        svg.append(line);
    }
    trend.forEach((point, index) => {
        const group = document.createElementNS(svgNs, "g");
        const title = document.createElementNS(svgNs, "title");
        title.textContent = `${utc.format(new Date(point.at))} UTC: ${number.format(point.events)} events, ${number.format(point.clientErrors)} 4xx, ${number.format(point.serverErrors)} 5xx`;
        group.append(title);
        let top = 100;
        for (const [value, className] of [[point.events - point.clientErrors - point.serverErrors, "ok"], [point.clientErrors, "client"], [point.serverErrors, "server"]]) {
            if (!value) continue;
            const height = value / ceiling * 100;
            top -= height;
            const rect = document.createElementNS(svgNs, "rect");
            Object.entries({ x: index * 10 + 1.5, y: top, width: 7, height, class: className })
                .forEach(([key, attribute]) => rect.setAttribute(key, attribute));
            group.append(rect);
        }
        svg.append(group);
    });
    const label = point => (days === 1 ? utcHour : utcDay).format(new Date(point.at));
    const yAxis = element("div", "y-axis");
    yAxis.append(element("span", "", compact.format(ceiling)), element("span", "", compact.format(ceiling / 2)), element("span", "", "0"));
    const xAxis = element("div", "x-axis");
    xAxis.append(element("span", "", label(trend[0])), element("span", "", label(trend[Math.floor(trend.length / 2)])), element("span", "", label(trend.at(-1))));
    const plot = element("div", "plot");
    plot.append(svg);
    byId("chart").replaceChildren(yAxis, plot, element("span", "corner"), xAxis);
}

function bars(target, items, empty) {
    if (!items.length) {
        byId(target).replaceChildren(element("li", "empty", empty));
        return;
    }
    const maximum = Math.max(...items.map(item => item.total));
    byId(target).replaceChildren(...items.map(({ label, total, detail, segments }) => {
        const row = element("li", "bar-row");
        const track = element("span", "bar-track");
        track.setAttribute("aria-hidden", "true");
        for (const [value, className] of segments) {
            if (!value) continue;
            const fill = element("span", `bar-fill ${className}`);
            fill.style.width = `${share(value, maximum) * 100}%`;
            track.append(fill);
        }
        row.append(element("span", "bar-label", label), element("span", "bar-value", detail), track);
        return row;
    }));
}

function statusClass(code) {
    if (code >= 500) return "server";
    if (code >= 400) return "client";
    return "ok";
}

function errorRate({ events, clientErrors, serverErrors }) {
    return share(clientErrors + serverErrors, events);
}

function renderUsage(result, days) {
    const { totals, previous } = result;
    stats("totals", [
        { label: "Requests", value: number.format(totals.events), note: change(totals.events, previous.events, days) },
        { label: "Error rate", value: percent.format(errorRate(totals)), note: change(errorRate(totals), errorRate(previous), days, { points: true, worseWhenUp: true }) },
        { label: "4xx client errors", value: number.format(totals.clientErrors), note: change(totals.clientErrors, previous.clientErrors, days, { worseWhenUp: true }) },
        { label: "5xx server errors", value: number.format(totals.serverErrors), note: change(totals.serverErrors, previous.serverErrors, days, { worseWhenUp: true }) },
    ]);
    byId("window").textContent = `${utc.format(new Date(result.from))} to ${utc.format(new Date(result.to))} UTC. The first and last buckets can be partial.`;
    renderTrend(result.trend, days);
    byId("trend-rows").replaceChildren(...result.trend.map(point => {
        const row = element("tr");
        const heading = element("th", "", utc.format(new Date(point.at)));
        heading.scope = "row";
        row.append(heading, ...[point.events, point.clientErrors, point.serverErrors].map(value => element("td", "", number.format(value))));
        return row;
    }));
    bars("areas", result.areas.map(area => ({
        label: area.area,
        total: area.events,
        detail: `${number.format(area.events)} · ${percent.format(share(area.events, totals.events))}`,
        segments: [[area.events - area.clientErrors - area.serverErrors, "ok"], [area.clientErrors, "client"], [area.serverErrors, "server"]],
    })), "No feature activity in this period.");
    bars("statuses", result.statuses.map(({ status: code, events }) => ({
        label: `${code} ${reasons[code] ?? ""}`.trim(),
        total: events,
        detail: `${number.format(events)} · ${percent.format(share(events, totals.events))}`,
        segments: [[events, statusClass(code)]],
    })), "No status codes recorded in this period.");
    const busiest = Math.max(...result.operations.map(operation => operation.events));
    byId("operation-rows").replaceChildren(...result.operations.map(operation => {
        const row = element("tr");
        const heading = element("th", "", operation.operation);
        heading.scope = "row";
        const shareCell = element("td", "share");
        const track = element("span", "bar-track inline");
        const fill = element("span", "bar-fill ok");
        fill.style.width = `${share(operation.events, busiest) * 100}%`;
        track.append(fill);
        shareCell.append(track, element("span", "visually-hidden", percent.format(share(operation.events, totals.events))));
        const rate = errorRate(operation);
        const rateCell = element("td", rate >= 0.05 ? "rate high" : "rate", percent.format(rate));
        row.append(heading, shareCell, ...[operation.events, operation.clientErrors, operation.serverErrors].map(value => element("td", "", number.format(value))), rateCell);
        return row;
    }));
}

async function loadUsage() {
    const days = selectedDays();
    // Hide earlier results first, so a failed request can't leave them labeled with the new resource or range.
    dashboard.hidden = true;
    status.textContent = "Querying Azure Monitor…";
    const result = await api("usage", { days });
    source(result.resource);
    if (!result.totals.events) {
        dashboard.hidden = true;
        status.textContent = result.previous.events
            ? `No requests recorded in this period, compared with ${number.format(result.previous.events)} in the ${periods[days]}.`
            : "No requests recorded for this resource in this period or the one before. If you expected activity, check that the deployed API sends telemetry to this component.";
        return;
    }
    renderUsage(result, days);
    dashboard.hidden = false;
    status.textContent = "Activity updated.";
}

async function loadStorageTotals() {
    storageDashboard.hidden = true;
    status.textContent = "Counting records in Azure Table Storage. Large tables can take a minute…";
    storageSnapshot = await api("totals");
    byId("automated-count").textContent = `(${number.format(storageSnapshot.automatedAccounts)})`;
    byId("storage-checked").textContent = `Counted ${utc.format(new Date(storageSnapshot.checkedAt))} UTC.`;
    renderStorageTotals();
    storageDashboard.hidden = false;
    status.textContent = "Data totals updated.";
}

function renderStorageTotals() {
    const result = includeAutomated.checked ? storageSnapshot.includingAutomated : storageSnapshot;
    const accountShare = count => ({ text: `${percent.format(share(count, result.accounts))} of accounts` });
    stats("storage-totals", [
        { label: "Registered accounts", value: number.format(result.accounts) },
        { label: "Accounts with logs", value: number.format(result.accountsWithLogs), note: accountShare(result.accountsWithLogs) },
        { label: "Accounts in circles", value: number.format(result.accountsInCircles), note: accountShare(result.accountsInCircles) },
        { label: "Inactive accounts", value: number.format(result.inactiveAccounts), note: { text: "No synced logs, circle, or registered push device" } },
        { label: "Viewing logs", value: number.format(result.logs) },
        { label: "Median logs per account", value: result.accountsWithLogs ? number.format(result.medianLogs) : "—", note: { text: "Among accounts with logs" } },
        { label: "Circles", value: number.format(result.circles) },
        { label: "Circles with 2+ members", value: number.format(result.multiMemberCircles), note: { text: `${percent.format(share(result.multiMemberCircles, result.circles))} of circles` } },
    ]);
    byId("engagement").replaceChildren(...[
        ["Reactions on shared visits", result.reactions],
        ["Replies on shared visits", result.replies],
        ["Movies on shared wishlists", result.wishlist],
        ["Push-registered devices", result.pushDevices],
    ].map(([label, value]) => {
        const row = element("div", "ledger-row");
        row.append(element("dt", "", label), element("dd", "", number.format(value)));
        return row;
    }));
    const tallest = Math.max(1, ...result.distribution.map(bucket => bucket.accounts));
    byId("distribution").replaceChildren(...result.distribution.map(bucket => {
        const item = element("li", "column");
        const bar = element("span", bucket.label === "No logs" ? "column-bar empty-bucket" : "column-bar");
        bar.style.height = `${Math.max(bucket.accounts ? 4 : 0, share(bucket.accounts, tallest) * 100)}%`;
        bar.setAttribute("aria-hidden", "true");
        const value = element("span", "column-value", number.format(bucket.accounts));
        const label = element("span", "column-label", bucket.label);
        const text = element("span", "visually-hidden", ` accounts with ${bucket.label === "No logs" ? "no logs" : `${bucket.label} logs`}`);
        item.append(value, element("span", "column-track"), label, text);
        item.querySelector(".column-track").append(bar);
        return item;
    }));
}

function browse(storage) {
    return run("Finding Azure subscriptions…", async () => {
        pickingStorage = storage;
        byId("resource-label").textContent = storage ? "Storage account" : "Application Insights resource";
        picker.hidden = true;
        const list = await api("subscriptions");
        candidates = [];
        filter.value = "";
        filter.disabled = true;
        renderResources();
        subscriptions.replaceChildren(new Option("Choose a subscription", ""), ...list.map(({ id, name }) => new Option(`${name} (${id.slice(0, 8)})`, id)));
        picker.hidden = list.length === 0;
        status.textContent = list.length ? "Choose a subscription to find its resources." : "No enabled Azure public cloud subscriptions found. Run az login and check account access.";
        return list.length ? subscriptions : byId(storage ? "storage-browse" : "browse");
    });
}

byId("browse").addEventListener("click", () => browse(false));
byId("storage-browse").addEventListener("click", () => browse(true));
subscriptions.addEventListener("change", () => run("Finding Azure resources…", async () => {
    candidates = [];
    filter.value = "";
    filter.disabled = true;
    renderResources();
    if (subscriptions.value) candidates = await api(pickingStorage ? "storage-accounts" : "resources", { subscription: subscriptions.value });
    filter.disabled = candidates.length === 0;
    renderResources();
    status.textContent = !subscriptions.value ? "Choose a subscription." : candidates.length
        ? (pickingStorage ? "Choose the Storage account that holds the TheaterLog table." : "Choose your deployment's component. TheaterLog components usually end in -insights.")
        : "No matching resources in this subscription.";
}));
filter.addEventListener("input", renderResources);
resources.addEventListener("change", () => { useResource.disabled = !resources.value; });
byId("cancel").addEventListener("click", () => {
    picker.hidden = true;
    error.hidden = true;
    status.textContent = "Picker closed. Your selection didn't change.";
    byId(pickingStorage ? "storage-browse" : "browse").focus();
});
useResource.addEventListener("click", () => run("Saving your private selection…", async () => {
    if (pickingStorage) {
        storageSource((await api("storage-select", { id: resources.value })).resource);
        picker.hidden = true;
        await loadStorageTotals();
        return byId("storage-refresh");
    }
    source((await api("select", { id: resources.value })).resource);
    picker.hidden = true;
    await loadUsage();
    return byId("refresh");
}));
byId("clear").addEventListener("click", () => run("Forgetting the Application Insights resource…", async () => {
    source((await api("select", { id: null })).resource);
    picker.hidden = true;
    status.textContent = "Application Insights resource cleared.";
    return byId("browse");
}));
byId("storage-clear").addEventListener("click", () => run("Forgetting the Storage account…", async () => {
    storageSource((await api("storage-select", { id: null })).resource);
    picker.hidden = true;
    status.textContent = "Storage account cleared.";
    return byId("storage-browse");
}));
byId("range").addEventListener("change", () => run("Querying Azure Monitor…", loadUsage));
byId("refresh").addEventListener("click", () => run("Querying Azure Monitor…", loadUsage));
byId("storage-refresh").addEventListener("click", () => run("Counting records…", loadStorageTotals));
includeAutomated.addEventListener("change", renderStorageTotals);
run("Loading your private settings…", async () => {
    const [insights, storage] = await Promise.allSettled([api("state"), api("storage-state")]);
    if (insights.status === "fulfilled") source(insights.value.resource);
    if (storage.status === "fulfilled") storageSource(storage.value.resource);
    status.textContent = "";
    if (insights.status === "fulfilled" && insights.value.resource) await loadUsage();
    const failures = [insights, storage].filter(result => result.status === "rejected");
    if (failures.length) throw new Error(failures.map(result => result.reason.message).join(" "));
    if (storage.status === "fulfilled" && storage.value.resource && !status.textContent) {
        status.textContent = "Select Count records to scan current totals.";
    }
});
