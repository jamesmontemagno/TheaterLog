import { AnalyticsError, azureToken, storageAccountFromId } from "./analytics.mjs";

const range = prefix => `(RowKey ge '${prefix}_' and RowKey lt '${prefix}\`')`;
const guid = "[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}";
const directoryKey = new RegExp(`^i_(${guid})$|^pd_(${guid})_.+$`);
const circleKey = new RegExp(`^g_${guid}$`);
const identityId = new RegExp(`^${guid}$`);
const partitionKey = new RegExp(`^(?:d|c)_.+$|^k_${guid}_${guid}$|^w_${guid}_${guid}_[asnm]_.+$`);
const activeWishlist = new RegExp(`^w_${guid}_${guid}_a_\\d{10}$`);
const invalid = () => new AnalyticsError("storage_response", "Azure Table Storage returned an unexpected response.");

export const logBuckets = [
    { label: "No logs", min: 0, max: 0 },
    { label: "1–5", min: 1, max: 5 },
    { label: "6–20", min: 6, max: 20 },
    { label: "21–50", min: 21, max: 50 },
    { label: "51–100", min: 51, max: 100 },
    { label: "Over 100", min: 101, max: Infinity },
];

function median(values) {
    if (!values.length) return 0;
    const sorted = [...values].sort((a, b) => a - b);
    const middle = sorted.length >> 1;
    return sorted.length % 2 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
}

function summarize(accounts, activity) {
    const withLogs = accounts.filter(account => account.logs).map(account => account.logs);
    return {
        ...activity,
        accounts: accounts.length,
        logs: withLogs.reduce((sum, value) => sum + value, 0),
        accountsWithLogs: withLogs.length,
        accountsInCircles: accounts.filter(account => account.inCircle).length,
        inactiveAccounts: accounts.filter(account => !account.logs && !account.inCircle && !account.devices).length,
        medianLogs: median(withLogs),
        pushDevices: accounts.reduce((sum, account) => sum + account.devices, 0),
        distribution: logBuckets.map(({ label, min, max }) => ({
            label, accounts: accounts.filter(({ logs }) => logs >= min && logs <= max).length,
        })),
    };
}

export function createTableData({ fetcher = fetch, token = azureToken } = {}) {
    return async id => {
        const account = storageAccountFromId(id);
        if (!account) throw new AnalyticsError("invalid_input", "Choose a valid Azure Storage account.");
        const accessToken = await token(account.subscription, "https://storage.azure.com/.default");
        const deadline = AbortSignal.timeout(120_000);

        async function scan(filter, columns, visit) {
            const url = new URL(`https://${account.name}.table.core.windows.net/TheaterLog()`);
            url.searchParams.set("$filter", filter);
            url.searchParams.set("$select", columns);
            url.searchParams.set("$top", "1000");
            for (let page = 0; page < 2000; page++) {
                let response;
                try {
                    response = await fetcher(url, {
                        redirect: "error", signal: deadline,
                        headers: {
                            Authorization: `Bearer ${accessToken}`, "x-ms-version": "2019-02-02",
                            "x-ms-date": new Date().toUTCString(), Accept: "application/json;odata=nometadata",
                            DataServiceVersion: "3.0", MaxDataServiceVersion: "3.0",
                        },
                    });
                } catch {
                    throw new AnalyticsError("storage_unavailable", "The totals scan timed out or Azure Table Storage could not be reached. No partial totals were returned.");
                }
                if (response.status === 401 || response.status === 403) {
                    throw new AnalyticsError("table_forbidden", "Could not read this table. Check Azure sign-in, Storage Table Data Reader access, and storage network rules.");
                }
                if (response.status === 404) throw new AnalyticsError("table_not_found", "TheaterLog table was not found in the selected Storage account.");
                if (!response.ok) throw new AnalyticsError("table_query", `Azure Table Storage query failed (HTTP ${response.status}). No partial totals were returned.`);
                let body;
                try { body = await response.json(); } catch { throw invalid(); }
                if (!Array.isArray(body?.value)) throw invalid();
                for (const entity of body.value) visit(entity);
                const nextPartition = response.headers.get("x-ms-continuation-nextpartitionkey");
                const nextRow = response.headers.get("x-ms-continuation-nextrowkey");
                if (!nextPartition && !nextRow) return;
                for (const [key, value] of [["NextPartitionKey", nextPartition], ["NextRowKey", nextRow]]) {
                    if (value) url.searchParams.set(key, value);
                    else url.searchParams.delete(key);
                }
            }
            throw new AnalyticsError("table_limit", "The totals scan reached its page limit. No partial totals were returned.");
        }

        const accounts = new Map();
        const devices = [];
        await scan(`PartitionKey eq 'directory' and (${range("i")} or ${range("pd")})`, "RowKey,AutomatedTest", entity => {
            const match = typeof entity?.RowKey === "string" && directoryKey.exec(entity.RowKey);
            if (!match) throw invalid();
            if (match[1]) {
                if (entity.AutomatedTest != null && typeof entity.AutomatedTest !== "boolean") throw invalid();
                accounts.set(match[1], { automated: entity.AutomatedTest === true, logs: 0, devices: 0, inCircle: false });
            } else devices.push(match[2]);
        });
        for (const id of devices) {
            const owner = accounts.get(id);
            if (owner) owner.devices++;
        }

        // Build both views from one scan so changing the filter never repeats the Azure reads.
        const all = { circles: 0, multiMemberCircles: 0, reactions: 0, replies: 0, wishlist: 0 };
        const standard = { ...all };
        // Rosters are embedded in circle JSON. Never request account or device payloads.
        await scan(`PartitionKey eq 'directory' and ${range("g")}`, "RowKey,Json", entity => {
            if (!circleKey.test(entity?.RowKey) || typeof entity.Json !== "string") throw invalid();
            let members;
            try { members = JSON.parse(entity.Json)?.members; } catch { throw invalid(); }
            if (!Array.isArray(members) || !members.length) throw invalid();
            const roster = new Set();
            for (const member of members) {
                const id = member?.identityId;
                if (typeof id !== "string" || !identityId.test(id)) throw invalid();
                const account = accounts.get(id);
                if (!account) continue;
                roster.add(account);
                account.inCircle = true;
            }
            if (!roster.size) return;
            all.circles++;
            if (roster.size >= 2) all.multiMemberCircles++;
            const regularMembers = [...roster].filter(member => !member.automated).length;
            if (regularMembers) standard.circles++;
            if (regularMembers >= 2) standard.multiMemberCircles++;
        });

        // Only rows in live account partitions count: deleted accounts lose their directory row before cleanup.
        if (accounts.size) {
            await scan(`${range("d")} or ${range("k")} or ${range("c")} or ${range("w")}`, "PartitionKey,RowKey,CommentAuthorId", entity => {
                const partition = entity?.PartitionKey;
                const key = entity?.RowKey;
                if (typeof partition !== "string" || typeof key !== "string") throw invalid();
                const owner = accounts.get(partition);
                if (!owner) return;
                if (!partitionKey.test(key)) throw invalid();
                if (key[0] === "d") {
                    owner.logs++;
                    return;
                }
                if (key[0] === "w" && !activeWishlist.test(key)) return;
                // Reactions and replies live in the log owner's partition, not the author's.
                const metric = key[0] === "k" ? "reactions" : key[0] === "c" ? "replies" : "wishlist";
                const author = key[0] === "k" ? key.slice(key.lastIndexOf("_") + 1) : entity.CommentAuthorId;
                if (author != null) {
                    if (typeof author !== "string" || !identityId.test(author)) throw invalid();
                    if (!accounts.has(author)) return;
                }
                all[metric]++;
                if (!owner.automated && !accounts.get(author)?.automated) standard[metric]++;
            });
        }

        const everyone = [...accounts.values()];
        const regular = everyone.filter(account => !account.automated);
        return {
            checkedAt: new Date().toISOString(),
            automatedAccounts: everyone.length - regular.length,
            ...summarize(regular, standard),
            includingAutomated: summarize(everyone, all),
        };
    };
}
