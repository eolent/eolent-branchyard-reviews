// Takes the operations of Branchyard's `sources` module that the screens call, from Branchyard's OpenAPI description (web/openapi/v1.json of eolent-branchyard, or /openapi/v1.json of a running
// Branchyard host), and writes them to openapi/sources.v1.json. Only these reads are taken: the screens show the projects that can be review targets and the pull requests of a project, and the
// reviews API knows a pull request by its id only.
//   node scripts/refresh-sources-spec.ts <path or URL>
//   then: pnpm api:generate
import { readFileSync, writeFileSync } from "node:fs";

const taken = [
    "/api/v1/projects",
    "/api/v1/projects/{projectId}",
    "/api/v1/pull-requests",
    "/api/v1/pull-requests/{pullRequestId}",
] as const;

const source = process.argv[2];
if (!source) {
    console.error(
        "Usage: node scripts/refresh-sources-spec.ts <path or URL of Branchyard's OpenAPI 3.1 description>",
    );
    process.exit(2);
}

const text = /^https?:\/\//.test(source) ? await (await fetch(source)).text() : readFileSync(source, "utf8");
const description = JSON.parse(text) as {
    openapi?: string;
    paths?: Record<string, { get?: unknown }>;
    components?: { schemas?: Record<string, unknown> };
};
if (!description.openapi?.startsWith("3.1")) {
    console.error("That is not an OpenAPI 3.1 description.");
    process.exit(1);
}

const paths: Record<string, { get: unknown }> = {};
for (const path of taken) {
    const get = description.paths?.[path]?.get;
    if (get === undefined) {
        console.error(`The description has no GET ${path}.`);
        process.exit(1);
    }
    paths[path] = { get };
}

// The operations refer to the problem details only; any other reference would need its schema here too.
const references = [...JSON.stringify(paths).matchAll(/"\$ref":"#\/components\/schemas\/([^"]+)"/g)].map(
    (m) => m[1],
);
const schemas: Record<string, unknown> = {};
for (const name of new Set(references)) {
    if (name === undefined || description.components?.schemas?.[name] === undefined) {
        console.error(`The description has no schema ${String(name)}.`);
        process.exit(1);
    }
    schemas[name] = description.components.schemas[name];
}

const subset = {
    openapi: description.openapi,
    info: { title: "Branchyard sources (the reads the reviews screens call)", version: "1.0.0" },
    paths,
    components: { schemas },
};
writeFileSync(new URL("../openapi/sources.v1.json", import.meta.url), JSON.stringify(subset, null, 2) + "\n");
console.log("openapi/sources.v1.json written. Run: pnpm api:generate");
