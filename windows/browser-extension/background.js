const host = "one.vuba.aigauge";
const claude = "https://claude.ai";
const mistral = "https://admin.mistral.ai";
const claudeResetFallback = [400, 403, 404, 422];
const browser = navigator.userAgentData?.brands.some(({ brand }) => brand === "Microsoft Edge")
    || /\bEdg\//.test(navigator.userAgent) ? "edge" : "chrome";
const organizationId = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const claudeWindows = ["five_hour", "seven_day", "seven_day_opus", "seven_day_sonnet", "seven_day_oauth_apps"];
let checking = false;
let pendingCheck = false;

async function getJson(url, headers = {}) {
    const initial = await requestJson(url, headers, "include");
    if (initial.status !== "signin") return initial;

    const permittedOrigin = new URL(url).origin;
    const tabs = await chrome.tabs.query({ url: `${permittedOrigin}/*` });
    const tab = tabs.find(candidate => candidate.active) ?? tabs[0];
    if (!tab?.id) return initial;
    try {
        const [{ result }] = await chrome.scripting.executeScript({
            target: { tabId: tab.id }, func: requestJson, args: [url, headers, "same-origin"]
        });
        return result ?? initial;
    } catch {
        return initial;
    }
}

async function requestJson(url, headers, credentials) {
    if (credentials === "same-origin" && new URL(url).origin !== location.origin) return { status: "signin" };
    try {
        const response = await fetch(url, {
            method: "GET",
            credentials,
            redirect: "manual",
            cache: "no-store",
            headers: { Accept: "application/json", ...headers },
            signal: AbortSignal.timeout(12000)
        });
        if (response.type === "opaqueredirect" || [401, 403].includes(response.status))
            return { status: "signin", code: response.status };
        if (response.status === 429) return { status: "wait" };
        if (!response.ok) return { status: "error", code: response.status };
        if (!response.headers.get("content-type")?.includes("application/json")) return { status: "error" };
        return { status: "ok", data: await response.json() };
    } catch (error) {
        return { status: error instanceof SyntaxError ? "error" : "offline" };
    }
}

function resetTime(value) {
    if (typeof value !== "string" || value.length > 40) return null;
    const timestamp = Date.parse(value);
    return Number.isFinite(timestamp) ? new Date(timestamp).toISOString() : null;
}

async function activeClaudeOrganization(organizations) {
    const ids = [...new Set(organizations.map(org => org?.uuid).filter(id => typeof id === "string" && organizationId.test(id)))];
    if (ids.length <= 1) return ids[0];

    const tabs = await chrome.tabs.query({ url: `${claude}/*` });
    tabs.sort((first, second) => Number(second.active) - Number(first.active));
    for (const tab of tabs) {
        try {
            const [{ result: active }] = await chrome.scripting.executeScript({
                target: { tabId: tab.id },
                func: async () => (await globalThis.cookieStore?.get("lastActiveOrg"))?.value
            });
            if (ids.includes(active)) {
                await chrome.storage.session.set({ claudeOrganization: active });
                return active;
            }
        } catch { /* The tab can close or navigate while it is being checked. */ }
    }
    const { claudeOrganization } = await chrome.storage.session.get("claudeOrganization");
    return ids.includes(claudeOrganization) ? claudeOrganization : undefined;
}

async function claudeQuota() {
    const replyOrganizations = await getJson(`${claude}/api/organizations`);
    if (replyOrganizations.status !== "ok") return { status: replyOrganizations.status };
    const organizations = Array.isArray(replyOrganizations.data) ? replyOrganizations.data : replyOrganizations.data?.organizations;
    if (!Array.isArray(organizations)) return { status: "error" };
    if (organizations.length === 0) return { status: "signin" };
    const id = await activeClaudeOrganization(organizations);
    if (!id) return { status: "org" };

    const url = `${claude}/api/organizations/${id}/usage`;
    const headers = { "anthropic-client-platform": "web_claude_ai", "anthropic-client-version": "1.0.0" };
    let reply = await getJson(`${url}?cedar_ember=1&skip_spend=1`, headers);
    if (claudeResetFallback.includes(reply.code)) reply = await getJson(url, headers);
    if (reply.status !== "ok") return { status: reply.status };
    if (!reply.data || typeof reply.data !== "object" || Array.isArray(reply.data)) return { status: "error" };
    const usage = {};
    for (const field of claudeWindows) {
        const window = reply.data[field];
        if (Number.isFinite(window?.utilization) && window.utilization >= 0) {
            usage[field] = { utilization: window.utilization, resets_at: resetTime(window.resets_at) };
        }
    }
    const resets = reply.data.cedar_ember;
    if (resets?.eligible === true && Array.isArray(resets.grants)) {
        const observed = new Set();
        const grants = [];
        for (const grant of resets.grants) {
            const expiry = resetTime(grant?.ends_at);
            if (typeof grant?.id !== "string" || !grant.id || observed.has(grant.id) || grant.paused === true
                || !Number.isSafeInteger(grant.resets_left) || grant.resets_left <= 0 || !expiry || Date.parse(expiry) <= Date.now()) continue;
            observed.add(grant.id);
            const clears = Array.isArray(grant.clears) ? grant.clears : [];
            const title = clears.length !== 1 ? "Usage limit reset" : clears[0] === "five_hour" ? "Session reset" : "Weekly reset";
            grants.push({ id: String(grants.length), resets_left: grant.resets_left, ends_at: expiry,
                label: typeof grant.label === "string" && grant.label.length <= 100 ? grant.label : title });
        }
        usage.cedar_ember = { eligible: true, grants };
    }
    return { status: "ok", usage };
}

async function mistralQuota() {
    const input = encodeURIComponent(JSON.stringify({ json: null, meta: { values: ["undefined"], v: 1 } }));
    const reply = await getJson(`${mistral}/api/local-trpc/billing.budget?input=${input}`, { "x-trpc-source": "nextjs-react" });
    if (reply.status !== "ok") return { status: reply.status };
    const budgets = reply.data?.result?.data?.json;
    if (!budgets || typeof budgets !== "object" || Array.isArray(budgets)) return { status: "error" };
    const budget = budgets.vibe_budget;
    const valid = Number.isFinite(budget?.usage_percentage) && budget.usage_percentage >= 0
        && Number.isFinite(budget?.initial_budget) && budget.initial_budget > 0
        && typeof budget?.currency === "string" && /^[A-Za-z]{3}$/.test(budget.currency);
    const vibe_budget = valid ? {
        usage_percentage: budget.usage_percentage, initial_budget: budget.initial_budget,
        currency: budget.currency, reset_at: resetTime(budget.reset_at)
    } : null;
    return { status: "ok", usage: { result: { data: { json: { vibe_budget } } } } };
}

async function syncQuota(trigger) {
    if (checking) {
        if (trigger === "manual" || trigger === "navigation") pendingCheck = true;
        return;
    }
    checking = true;
    try {
        const { lastQuotaCheck = 0, lastBrowserRefresh = 0 } = await chrome.storage.session.get(["lastQuotaCheck", "lastBrowserRefresh"]);
        const settings = await chrome.runtime.sendNativeMessage(host, { action: "settings", browser });
        if (!settings?.active) {
            await chrome.action.setBadgeText({ text: "" });
            return;
        }
        const seconds = settings.refreshSeconds ?? settings.refreshMinutes * 60;
        const queued = settings.refreshRequest && settings.refreshRequest > lastBrowserRefresh;
        if (trigger === "timer" && !queued && (seconds === 0 || Date.now() - lastQuotaCheck < seconds * 1000)) return;
        if (trigger === "navigation" && !queued && Date.now() - lastQuotaCheck < 5000) return;
        await chrome.action.setBadgeText({ text: "…" });
        const [claude, mistral] = await Promise.all([
            settings.claude ? checkProvider(claudeQuota) : null,
            settings.mistral ? checkProvider(mistralQuota) : null
        ]);
        const saved = await chrome.runtime.sendNativeMessage(host, { action: "quota", browser, claude, mistral });
        if (saved?.active) {
            const checked = { lastQuotaCheck: Date.now() };
            if (queued) checked.lastBrowserRefresh = settings.refreshRequest;
            await chrome.storage.session.set(checked);
        }
        const attention = !saved?.active || [claude, mistral].some(result => result && result.status !== "ok");
        await chrome.action.setBadgeText({ text: attention ? "!" : "" });
    } catch {
        await chrome.action.setBadgeText({ text: "!" });
    } finally {
        checking = false;
        if (pendingCheck) {
            pendingCheck = false;
            void syncQuota("manual");
        }
    }
}

async function checkProvider(read) {
    let timer;
    try {
        const timeout = new Promise(resolve => {
            timer = setTimeout(() => resolve({ status: "offline" }), 25000);
        });
        return await Promise.race([read(), timeout]);
    } catch {
        return { status: "error" };
    } finally {
        clearTimeout(timer);
    }
}

async function ensureAlarm() {
    const alarm = await chrome.alarms.get("aigauge");
    if (alarm?.periodInMinutes !== 0.5) await chrome.alarms.create("aigauge", { periodInMinutes: 0.5 });
}

function start() { void syncQuota("startup"); }

chrome.runtime.onInstalled.addListener(start);
chrome.runtime.onStartup.addListener(start);
chrome.alarms.onAlarm.addListener(alarm => { if (alarm.name === "aigauge") void syncQuota("timer"); });
chrome.action.onClicked.addListener(() => void syncQuota("manual"));
chrome.tabs.onUpdated.addListener((id, change, tab) => {
    if (change.status === "complete" && (tab.url?.startsWith(`${claude}/`) || tab.url?.startsWith(`${mistral}/`))) {
        void syncQuota("navigation");
    }
});
void ensureAlarm().catch(() => {});
