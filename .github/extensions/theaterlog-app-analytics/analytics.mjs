import { execFile } from "node:child_process";
import { promisify } from "node:util";

export class AnalyticsError extends Error {
    constructor(code, message) {
        super(message);
        this.code = code;
    }
}

const uuid = "[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}";
export const isSubscription = value => typeof value === "string" && new RegExp(`^${uuid}$`, "i").test(value);
// Azure naming rules: resource groups allow Unicode letters and digits plus _().- and can't end with a period;
// component names exclude %&\?/ and control characters and can't end with a space or period.
const resourceGroup = String.raw`[\p{L}\p{Nd}_().-]{0,89}[\p{L}\p{Nd}_()-]`;
const componentName = String.raw`[^%&\\?/\p{Cc}]{0,259}[^%&\\?/\p{Cc} .]`;
const resourcePattern = new RegExp(`^/subscriptions/(${uuid})/resourceGroups/(${resourceGroup})/providers/Microsoft\\.Insights/components/(${componentName})$`, "iu");
export function resourceFromId(id) {
    const match = typeof id === "string" && resourcePattern.exec(id);
    return match ? { id, subscription: match[1], group: match[2], name: match[3] } : null;
}
// Storage account names are also DNS labels, so they stay strictly lowercase alphanumeric.
const tableAccountPattern = new RegExp(`^/subscriptions/(${uuid})/resourceGroups/(${resourceGroup})/providers/Microsoft\\.Storage/storageAccounts/([a-z0-9]{3,24})$`, "iu");
export function storageAccountFromId(id) {
    const match = typeof id === "string" && tableAccountPattern.exec(id);
    return match ? { id, subscription: match[1], group: match[2], name: match[3].toLowerCase() } : null;
}

const endpoint = "https://api.loganalytics.azure.com";
// The REST hostname and Entra token audience differ for some tenants.
const logsScope = "https://api.loganalytics.io/.default";
const run = promisify(execFile);
async function azureCli(args) {
    try {
        // On Windows Azure CLI ships as az.cmd. Callers pass only fixed arguments and validated UUIDs.
        const command = ["az", ...args, "--output", "json", "--only-show-errors"];
        const windows = process.platform === "win32";
        const { stdout } = await run(windows ? "cmd.exe" : command[0],
            windows ? ["/d", "/c", ...command] : command.slice(1),
            { timeout: 30_000, maxBuffer: 8 * 1024 * 1024, windowsHide: true });
        return JSON.parse(stdout);
    } catch (error) {
        if (error.code === "ENOENT" || (process.platform === "win32" && /'az' is not recognized/.test(error.stderr ?? ""))) {
            throw new AnalyticsError("cli_missing", "Install Azure CLI on the machine running this Copilot session, then run az login.");
        }
        const diagnostic = error.stderr ?? "";
        if (/AADSTS500011|invalid_resource/i.test(diagnostic)) {
            throw new AnalyticsError("azure_audience", "Your Azure tenant does not recognize the Azure Monitor Logs API. Check tenant access with your Azure administrator.");
        }
        if (/az login|interaction_required/i.test(diagnostic)) {
            throw new AnalyticsError("azure_login", "Sign in again with az login on the machine running this Copilot session.");
        }
        throw new AnalyticsError("cli_failed", "Azure CLI could not complete the request. Check your Azure login, access, and connection, then retry.");
    }
}

const badResponse = () => new AnalyticsError("azure_response", "Azure returned an unexpected analytics response.");
export async function azureToken(subscription, scope, cli = azureCli) {
    const result = await cli(["account", "get-access-token", "--subscription", subscription, "--scope", scope]);
    if (typeof result?.accessToken !== "string" || !/^[A-Za-z0-9._~-]+$/.test(result.accessToken)) throw badResponse();
    return result.accessToken;
}
const dayMs = 86_400_000;
const iso = time => new Date(time).toISOString();
const eventSource = `customEvents
| where name == "theaterlog.request" and cloud_RoleName == "TheaterLog"
| extend Operation = tostring(customDimensions.operation), Status = toint(customDimensions.status)
| where isnotempty(Operation) and Status between (100 .. 599)
| extend Weight = tolong(coalesce(itemCount, 1))`;
export function usageQuery(days, now) {
    if (![1, 7, 30].includes(days)) throw new AnalyticsError("invalid_input", "Choose 1, 7, or 30 days.");
    const step = days === 1 ? 3_600_000 : dayMs;
    const start = now - days * dayMs;
    const previous = start - days * dayMs;
    const kql = `${eventSource}
| where timestamp >= datetime(${iso(start)}) and timestamp < datetime(${iso(now)})
| summarize Events = sum(Weight), ClientErrors = sumif(Weight, Status between (400 .. 499)), ServerErrors = sumif(Weight, Status between (500 .. 599))
    by Bucket = bin(timestamp, ${days === 1 ? "1h" : "1d"}), Operation`;
    // Status codes for this period, plus the preceding period of equal length for comparison.
    const statusKql = `${eventSource}
| where timestamp >= datetime(${iso(previous)}) and timestamp < datetime(${iso(now)})
| summarize Events = sum(Weight) by Period = iff(timestamp >= datetime(${iso(start)}), "current", "previous"), Status`;
    return { kql, statusKql, previous, start, now, step };
}

const counts = () => ({ events: 0, clientErrors: 0, serverErrors: 0 });
const isCount = value => Number.isSafeInteger(value) && value >= 0;

export function featureArea(operation) {
    const [root, second] = operation.split(".");
    if (root === "identity" || root === "me") return "Accounts";
    if (root === "viewings" || root === "diary" || root === "sync") return "Diary and sync";
    if (root === "movies") return "Movies";
    if (root === "notifications") return "Notifications";
    if (root === "groups" && second?.startsWith("wishlist")) return "Wishlists";
    if (root === "groups" && ["react", "unreact", "comment", "uncomment"].includes(second)) return "Reactions and replies";
    if (root === "groups") return "Circles";
    return "Other";
}

function resultRows(body, names) {
    if (body?.error) throw new AnalyticsError("partial_query", "Azure did not return complete analytics. Retry or check your log permissions.");
    const permissions = body?.permissions;
    if (permissions && (permissions.resources?.some(resource => resource.denySources?.length)
        || permissions.dataSources?.some(source => source.denyTables?.some(table => /^(?:tables\.)?(?:appevents|customevents)$/i.test(table))))) {
        throw new AnalyticsError("azure_forbidden", "Your Azure account cannot read all of the selected resource's AppEvents logs.");
    }
    const table = body?.tables?.find?.(item => item.name === "PrimaryResult");
    if (!Array.isArray(table?.columns) || !Array.isArray(table.rows)) throw badResponse();
    const indices = names.map(name => table.columns.findIndex(column => column.name === name));
    if (indices.includes(-1)) throw badResponse();
    return table.rows.map(row => {
        if (!Array.isArray(row)) throw badResponse();
        return indices.map(index => row[index]);
    });
}

export function summarize(body, { start, now, step }, statusBody) {
    const trend = new Map();
    for (let time = Math.floor(start / step) * step; time < now; time += step) {
        trend.set(time, { at: new Date(time).toISOString(), ...counts() });
    }
    const operations = new Map();
    const areas = new Map();
    const totals = counts();
    for (const [bucket, operation, events, clientErrors, serverErrors] of resultRows(body, ["Bucket", "Operation", "Events", "ClientErrors", "ServerErrors"])) {
        const point = trend.get(Date.parse(bucket));
        if (!point || typeof operation !== "string" || !/^[A-Za-z][A-Za-z.]{0,79}$/.test(operation)
            || ![events, clientErrors, serverErrors].every(isCount)
            || clientErrors + serverErrors > events) throw badResponse();
        if (!operations.has(operation)) operations.set(operation, { operation, ...counts() });
        const area = featureArea(operation);
        if (!areas.has(area)) areas.set(area, { area, ...counts() });
        for (const target of [totals, point, operations.get(operation), areas.get(area)]) {
            target.events += events;
            target.clientErrors += clientErrors;
            target.serverErrors += serverErrors;
        }
    }
    const statuses = new Map();
    const previous = counts();
    for (const [period, status, events] of resultRows(statusBody, ["Period", "Status", "Events"])) {
        if (!["current", "previous"].includes(period) || !Number.isInteger(status) || status < 100 || status > 599 || !isCount(events)) throw badResponse();
        if (period === "current") statuses.set(status, (statuses.get(status) ?? 0) + events);
        else {
            previous.events += events;
            if (status >= 500) previous.serverErrors += events;
            else if (status >= 400) previous.clientErrors += events;
        }
    }
    const byEvents = (a, b) => b.events - a.events;
    return {
        from: iso(start), to: iso(now), totals, previous, trend: [...trend.values()],
        operations: [...operations.values()].sort((a, b) => byEvents(a, b) || a.operation.localeCompare(b.operation)),
        areas: [...areas.values()].sort((a, b) => byEvents(a, b) || a.area.localeCompare(b.area)),
        statuses: [...statuses].map(([status, events]) => ({ status, events })).sort((a, b) => byEvents(a, b) || a.status - b.status),
    };
}

export function createAzure({ cli = azureCli, fetcher = fetch, clock = Date.now } = {}) {
    return {
        async subscriptions() {
            const list = await cli(["account", "list"]);
            if (!Array.isArray(list)) throw badResponse();
            const enabled = list.filter(item => item.state === "Enabled" && item.cloudName === "AzureCloud");
            if (!enabled.every(item => isSubscription(item.id) && typeof item.name === "string")) throw badResponse();
            return enabled.map(({ id, name }) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name));
        },
        async resources(subscription, kind = "insights") {
            if (!isSubscription(subscription)) throw new AnalyticsError("invalid_input", "Choose a valid Azure subscription.");
            const storage = kind === "storage";
            const list = await cli(["resource", "list", "--subscription", subscription, "--resource-type",
                storage ? "Microsoft.Storage/storageAccounts" : "Microsoft.Insights/components"]);
            if (!Array.isArray(list)) throw badResponse();
            const parse = storage ? storageAccountFromId : resourceFromId;
            const resources = [];
            for (const item of list) {
                if (typeof item?.id !== "string") throw badResponse();
                const owner = /^\/subscriptions\/([^/]+)\//i.exec(item.id)?.[1];
                if (owner?.toLowerCase() !== subscription.toLowerCase()) throw badResponse();
                // Skip an unaddressable ID rather than hiding every other resource in the subscription.
                const resource = parse(item.id);
                if (resource) resources.push(resource);
            }
            return resources.sort((a, b) => a.name.localeCompare(b.name) || a.group.localeCompare(b.group));
        },
        async usage(id, days) {
            const resource = resourceFromId(id);
            if (!resource) throw new AnalyticsError("invalid_input", "Choose an Application Insights resource.");
            const query = usageQuery(days, clock());
            const accessToken = await azureToken(resource.subscription, logsScope, cli);
            const url = `${endpoint}/v1/${id.split("/").slice(1).map(encodeURIComponent).join("/")}/query`;
            async function run(kql, from) {
                let response;
                try {
                    response = await fetcher(url, {
                        method: "POST", redirect: "error", signal: AbortSignal.timeout(30_000),
                        headers: { Authorization: `Bearer ${accessToken}`, "Content-Type": "application/json", Prefer: "include-permissions=true" },
                        body: JSON.stringify({ query: kql, timespan: `${iso(from)}/${iso(query.now)}` }),
                    });
                } catch {
                    throw new AnalyticsError("azure_unavailable", "Azure Monitor could not be reached. Check your connection and retry.");
                }
                switch (response.status) {
                    case 200: break;
                    case 401: throw new AnalyticsError("azure_login", "Azure Monitor did not accept your sign-in. Run az login and retry.");
                    case 403: throw new AnalyticsError("azure_forbidden", "Your Azure account does not have permission to read logs for this resource.");
                    case 404: throw new AnalyticsError("azure_not_found", "Azure Monitor could not find this resource. Choose it again or check your access.");
                    case 429: throw new AnalyticsError("azure_throttled", "Azure Monitor is limiting requests. Wait a moment and retry.");
                    default: throw new AnalyticsError("azure_query", `Azure Monitor query failed (HTTP ${response.status}). Check the resource and retry.`);
                }
                try { return await response.json(); } catch { throw badResponse(); }
            }
            const [body, statusBody] = await Promise.all([run(query.kql, query.start), run(query.statusKql, query.previous)]);
            return summarize(body, query, statusBody);
        },
    };
}
