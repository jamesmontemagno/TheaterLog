import { createHash, randomUUID } from "node:crypto";
import { mkdir, readFile, rename, rm, writeFile } from "node:fs/promises";
import { homedir } from "node:os";
import { join } from "node:path";
import { AnalyticsError, resourceFromId, storageAccountFromId } from "./analytics.mjs";

const format = "theaterlog-app-analytics";

export function createStore(workspace, home = process.env.COPILOT_HOME || join(homedir(), ".copilot"), kind = "insights") {
    const key = createHash("sha256").update(process.platform === "win32" ? workspace.toLowerCase() : workspace).digest("hex");
    const folder = join(home, "extension-data", format);
    const storage = kind === "storage";
    const filename = `${key}${storage ? "-storage" : ""}.json`;
    const file = join(folder, filename);
    const validate = storage ? storageAccountFromId : resourceFromId;
    const recordFormat = storage ? `${format}-storage` : format;

    async function read() {
        let text;
        try {
            text = await readFile(file, "utf8");
        } catch (error) {
            if (error.code === "ENOENT") return null;
            throw new AnalyticsError("storage_read", "Could not read the private analytics settings. Check Copilot home access.");
        }
        try {
            const record = JSON.parse(text);
            if (record?.format !== recordFormat || record.version !== 1 || !(record.resource === null || validate(record.resource))) {
                throw new Error("Invalid settings shape");
            }
            return record.resource;
        } catch {
            throw new AnalyticsError("storage_invalid", `The private analytics settings are invalid or unsupported. Inspect ${filename} in Copilot extension storage before retrying.`);
        }
    }

    return {
        read,
        async write(resource) {
            if (resource !== null && !validate(resource)) throw new AnalyticsError("invalid_input", "Choose a valid Azure resource.");
            await read();
            const temporary = join(folder, `${randomUUID()}.tmp`);
            try {
                await mkdir(folder, { recursive: true, mode: 0o700 });
                await writeFile(temporary, JSON.stringify({ format: recordFormat, version: 1, resource }), { flag: "wx", mode: 0o600 });
                await rename(temporary, file);
            } catch {
                await rm(temporary, { force: true }).catch(() => {});
                throw new AnalyticsError("storage_write", "Could not save the private analytics settings. Check Copilot home access.");
            }
        },
    };
}
