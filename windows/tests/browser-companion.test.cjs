const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const root = path.join(__dirname, "..");
const extension = path.join(root, "browser-extension");
const manifest = JSON.parse(fs.readFileSync(path.join(extension, "manifest.json"), "utf8"));
const keyHash = crypto.createHash("sha256").update(Buffer.from(manifest.key, "base64")).digest("hex");
const extensionId = keyHash.slice(0, 32).replace(/[0-9a-f]/g, digit => String.fromCharCode(97 + parseInt(digit, 16)));
assert.match(fs.readFileSync(path.join(root, "BrowserIntegration.cs"), "utf8"), new RegExp(`chrome-extension://${extensionId}/`));
assert(!manifest.permissions.includes("cookies"));

async function testBrowser(active, tabFallback = false, brokenClaude = false) {
    const calls = [];
    const requests = [];
    const session = {};
    let alarm;
    let refreshRequest;
    let denySave = false;
    const expires = new Date(Date.now() + 86400000).toISOString();
    const organization = "00000000-0000-0000-0000-000000000002";
    const event = { addListener() {} };
    const context = vm.createContext({
        AbortSignal, setTimeout, clearTimeout,
        URL,
        navigator: { userAgentData: { brands: [{ brand: "Microsoft Edge" }] }, userAgent: "" },
        chrome: {
            runtime: {
                onInstalled: event, onStartup: event,
                async sendNativeMessage(host, message) {
                    assert.equal(host, "one.vuba.aigauge");
                    calls.push(JSON.parse(JSON.stringify(message)));
                    return { active: active && !(denySave && message.action === "quota"),
                        claude: true, mistral: true, refreshSeconds: 120, refreshRequest };
                }
            },
            alarms: { onAlarm: event, async get() { return alarm; }, async create(_, options) { alarm = options; } },
            action: { onClicked: event, async setBadgeText() {} },
            tabs: { onUpdated: event, async query({ url }) {
                if (brokenClaude && url === "https://claude.ai/*") throw new Error("Claude tab closed");
                return [{ id: 1, active: true }];
            } },
            scripting: {
                async executeScript({ func, args }) {
                    if (!args) return [{ result: organization }];
                    context.location = { origin: new URL(args[0]).origin };
                    return [{ result: await func(...args) }];
                }
            },
            storage: { session: { async get(keys) { return Object.fromEntries([keys].flat().map(key => [key, session[key]])); },
                async set(data) { Object.assign(session, data); } } }
        },
        async fetch(url, options) {
            const request = new URL(url);
            requests.push(request);
            assert.equal(options.method, "GET");
            assert(["include", "same-origin"].includes(options.credentials));
            assert.equal(options.redirect, "manual");
            assert(!Object.keys(options.headers).some(name => /^(authorization|cookie)$/i.test(name)));
            if (tabFallback && options.credentials === "include") return { ok: false, status: 401 };
            const fixture = {
                "/api/organizations": [{ uuid: organization, name: "fixture-private-organization" },
                    { uuid: "00000000-0000-0000-0000-000000000003" }],
                [`/api/organizations/${organization}/usage`]: {
                    five_hour: { utilization: 40, resets_at: "2026-12-10T22:00:00Z", account: "fixture-private-account" },
                    cedar_ember: { eligible: true, grants: [{ id: "fixture-private-id", ends_at: expires, clears: ["five_hour"], resets_left: 2 }] }
                },
                "/api/local-trpc/billing.budget": {
                    result: { data: { json: { vibe_budget: { usage_percentage: 25, initial_budget: 10, currency: "EUR" },
                        api_budget: { usage_percentage: 100, initial_budget: 50, currency: "USD" } } } }
                }
            }[request.pathname];
            assert(fixture, "Only expected provider endpoints are read");
            return { ok: true, headers: { get: () => "application/json" }, async json() { return fixture; } };
        }
    });

    vm.runInContext(fs.readFileSync(path.join(extension, "background.js"), "utf8"), context);
    await vm.runInContext("syncQuota('manual')", context);
    assert.equal(alarm?.periodInMinutes, 0.5, "An alarm is restored when the worker starts without one");
    assert.deepEqual(calls[0], { action: "settings", browser: "edge" });
    if (!active) {
        assert.equal(requests.length, 0);
        return;
    }
    assert.deepEqual(calls[1].claude, brokenClaude ? { status: "error" } : { status: "ok", usage: {
        five_hour: { utilization: 40, resets_at: "2026-12-10T22:00:00.000Z" },
        cedar_ember: { eligible: true, grants: [{ id: "0", ends_at: expires, label: "Session reset", resets_left: 2 }] }
    } });
    assert.deepEqual(calls[1].mistral.usage.result.data.json, { vibe_budget: { usage_percentage: 25, initial_budget: 10, currency: "EUR", reset_at: null } });
    assert(!JSON.stringify(calls).includes("fixture-private"));
    await vm.runInContext("syncQuota('timer')", context);
    assert.equal(requests.length, brokenClaude ? 3 : tabFallback ? 6 : 3,
        "Immediate timer checks reuse the configured refresh interval");
    refreshRequest = Date.now();
    denySave = true;
    await vm.runInContext("syncQuota('timer')", context);
    assert.equal(calls.at(-1).action, "quota", "A queued check bypasses the regular refresh interval");
    assert.equal(session.lastBrowserRefresh, undefined, "A rejected snapshot leaves the queued check pending");
    denySave = false;
    await vm.runInContext("syncQuota('timer')", context);
    assert.equal(session.lastBrowserRefresh, refreshRequest, "The request is consumed only after the app accepts quota");
}

(async () => {
    await testBrowser(false);
    await testBrowser(true);
    await testBrowser(true, true);
    await testBrowser(true, true, true);
    console.log("Browser companion quota checks passed.");
})().catch(error => { console.error(error); process.exitCode = 1; });
