import { randomBytes, timingSafeEqual } from "node:crypto";
import { readFile } from "node:fs/promises";
import { createServer } from "node:http";
import { AnalyticsError, resourceFromId, storageAccountFromId } from "./analytics.mjs";

const assets = new Map([
    ["/", ["index.html", "text/html"]],
    ["/app.mjs", ["app.mjs", "text/javascript"]],
    ["/styles.css", ["styles.css", "text/css"]],
]);
const csp = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'";
const invalid = message => new AnalyticsError("invalid_input", message);

async function readInput(request) {
    if (request.headers["content-type"] !== "application/json") throw invalid("Expected application/json.");
    const chunks = [];
    let size = 0;
    for await (const chunk of request.iterator({ destroyOnReturn: false })) {
        size += chunk.length;
        if (size > 2048) {
            request.resume();
            throw invalid("Request exceeds 2 KiB.");
        }
        chunks.push(chunk);
    }
    let body;
    try { body = JSON.parse(Buffer.concat(chunks)); } catch { throw invalid("Expected a JSON object."); }
    if (!body || typeof body !== "object" || Array.isArray(body)) throw invalid("Expected a JSON object.");
    return body;
}

export async function startServer({ store, tableStore, tableData, azure, report }) {
    const nonce = randomBytes(32).toString("hex");
    const subscriptions = new Set();
    const resources = new Set();
    const tableAccounts = new Set();
    let url;

    const actions = new Map([
        ["/api/state", { keys: [], run: async () => ({ resource: resourceFromId(await store.read()) }) }],
        ["/api/subscriptions", { keys: [], run: async () => {
            const items = await azure.subscriptions();
            subscriptions.clear();
            resources.clear();
            tableAccounts.clear();
            for (const { id } of items) subscriptions.add(id);
            return items;
        } }],
        ["/api/resources", { keys: ["subscription"], run: async ({ subscription }) => {
            if (!subscriptions.has(subscription)) throw invalid("Choose a subscription from the current list.");
            const items = await azure.resources(subscription);
            for (const { id } of items) resources.add(id);
            return items;
        } }],
        ["/api/select", { keys: ["id"], run: async ({ id }) => {
            if (id !== null && !resources.has(id)) throw invalid("Choose an Application Insights resource from the current list.");
            await store.write(id);
            return { resource: resourceFromId(id) };
        } }],
        ["/api/storage-state", { keys: [], run: async () => ({ resource: storageAccountFromId(await tableStore.read()) }) }],
        ["/api/storage-accounts", { keys: ["subscription"], run: async ({ subscription }) => {
            if (!subscriptions.has(subscription)) throw invalid("Choose a subscription from the current list.");
            const items = await azure.resources(subscription, "storage");
            for (const { id } of items) tableAccounts.add(id);
            return items;
        } }],
        ["/api/storage-select", { keys: ["id"], run: async ({ id }) => {
            if (id !== null && !tableAccounts.has(id)) throw invalid("Choose a Storage account from the current list.");
            await tableStore.write(id);
            return { resource: storageAccountFromId(id) };
        } }],
        ["/api/totals", { keys: [], run: async () => {
            const id = await tableStore.read();
            if (!id) throw invalid("Choose a Storage account first.");
            return tableData(id);
        } }],
        ["/api/usage", { keys: ["days"], run: async ({ days }) => {
            if (![1, 7, 30].includes(days)) throw invalid("Choose 1, 7, or 30 days.");
            const id = await store.read();
            if (!id) throw invalid("Choose an Application Insights resource first.");
            return { resource: resourceFromId(id), ...await azure.usage(id, days) };
        } }],
    ]);

    const server = createServer({ requestTimeout: 15_000 }, async (request, response) => {
        function send(status, value, type = "application/json") {
            response.writeHead(status, {
                "Content-Type": `${type}; charset=utf-8`, "Cache-Control": "no-store",
                "X-Content-Type-Options": "nosniff", "Referrer-Policy": "no-referrer", "Content-Security-Policy": csp,
            });
            response.end(type === "application/json" ? JSON.stringify(value) : value);
        }
        try {
            if (request.headers.host !== new URL(url).host) {
                send(403, { error: "Cross-origin requests are not allowed." });
                return;
            }
            const target = new URL(request.url, url);
            if (target.origin !== url) {
                send(403, { error: "Invalid request origin." });
                return;
            }
            // A cross-site host may embed the page, but it can't read the nonce; assets and API calls stay same-origin.
            const embedding = request.method === "GET" && target.pathname === "/" && request.headers["sec-fetch-mode"] === "navigate";
            if ((request.headers["sec-fetch-site"] === "cross-site" && !embedding)
                || (request.headers.origin && request.headers.origin !== url)) {
                send(403, { error: "Cross-origin requests are not allowed." });
                return;
            }
            const asset = assets.get(target.pathname);
            const theme = target.pathname === "/" && [...target.searchParams.keys()].length === 1
                && ["light", "dark"].includes(target.searchParams.get("scoutTheme")) ? target.searchParams.get("scoutTheme") : "";
            if (request.method === "GET" && asset && (!target.search || theme)) {
                const [file, type] = asset;
                let text = await readFile(new URL(`./assets/${file}`, import.meta.url), "utf8");
                if (file === "index.html") text = text.replace("CANVAS_NONCE", nonce).replace("CANVAS_THEME", theme);
                send(200, text, type);
                return;
            }
            const action = actions.get(target.pathname);
            if (request.method === "POST" && action && !target.search) {
                const supplied = request.headers["x-analytics-nonce"];
                if (typeof supplied !== "string" || !/^[0-9a-f]{64}$/.test(supplied)
                    || !timingSafeEqual(Buffer.from(nonce), Buffer.from(supplied))) {
                    send(403, { error: "Invalid request token. Reopen the canvas." });
                    return;
                }
                const input = await readInput(request);
                if (Object.keys(input).length !== action.keys.length
                    || action.keys.some(key => !Object.hasOwn(input, key))) throw invalid("Unexpected request fields.");
                send(200, await action.run(input));
                return;
            }
            send(404, { error: "Not found." });
        } catch (error) {
            report(error);
            const known = error instanceof AnalyticsError;
            send(error.code === "invalid_input" ? 400 : 500,
                { error: known ? error.message : "Analytics hit an unexpected error. Check extension diagnostics." });
        }
    });
    await new Promise((resolve, reject) => {
        server.once("error", reject);
        server.listen(0, "127.0.0.1", resolve);
    });
    url = `http://127.0.0.1:${server.address().port}`;
    return { url, close: () => new Promise((resolve, reject) => server.close(error => error ? reject(error) : resolve())) };
}
