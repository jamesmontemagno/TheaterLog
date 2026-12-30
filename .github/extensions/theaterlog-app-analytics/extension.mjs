import { CanvasError, createCanvas, joinSession } from "@github/copilot-sdk/extension";
import { realpath } from "node:fs/promises";
import declaration from "./extension.json" with { type: "json" };
import { AnalyticsError, createAzure } from "./analytics.mjs";
import { startServer } from "./server.mjs";
import { createStore } from "./storage.mjs";
import { createTableData } from "./tables.mjs";

const canvas = declaration.canvases[0];
const instances = new Map();
const azure = createAzure();
const workspace = await realpath(new URL("../../../", import.meta.url));
const store = createStore(workspace);
const tableStore = createStore(workspace, undefined, "storage");
const tableData = createTableData();

function report(error) {
    session.log(error instanceof AnalyticsError ? `${error.code}: ${error.message}` : "Unexpected analytics extension error.", { level: "error" });
}

function handled(handler) {
    return async context => {
        try {
            return await handler(context);
        } catch (error) {
            report(error);
            throw error instanceof AnalyticsError
                ? new CanvasError(error.code, error.message)
                : new CanvasError("analytics_error", "Could not initialize the analytics canvas. Check extension diagnostics.");
        }
    };
}

const session = await joinSession({
    canvases: [createCanvas({
        ...canvas,
        actions: canvas.actions.map(action => ({
            ...action,
            handler: handled(async ({ input }) => {
                if (input != null) throw new AnalyticsError("invalid_input", "get_status takes no input.");
                return { configured: (await store.read()) !== null };
            }),
        })),
        open: handled(async ({ instanceId }) => {
            const configured = (await store.read()) !== null;
            let entry = instances.get(instanceId);
            if (!entry) {
                entry = startServer({ store, tableStore, tableData, azure, report });
                instances.set(instanceId, entry);
            }
            try {
                return { url: (await entry).url, title: canvas.displayName, status: configured ? "Azure resource selected" : "Choose an Azure resource" };
            } catch (error) {
                if (instances.get(instanceId) === entry) instances.delete(instanceId);
                throw error;
            }
        }),
        onClose: handled(async ({ instanceId }) => {
            const entry = instances.get(instanceId);
            instances.delete(instanceId);
            if (entry) await (await entry).close();
        }),
    })],
});
