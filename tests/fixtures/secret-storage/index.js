const id = "test-token";
const ok = () => Uint8Array.from("secret-storage-ok", char => char.charCodeAt(0));

async function check(api, expected) {
    if ("secretStorage" in api || "get" in api.secrets) throw new Error("Plaintext API available.");
    const status = await api.secrets.status({ id });
    if (Object.keys(status).sort().join(",") !== "authorized,configured" ||
        status.authorized !== expected || status.configured !== expected)
        throw new Error("Incorrect credential status.");
    return ok();
}

globalThis.handlers = {
    async write(_, api) { return check(api, true); },
    async read(_, api) { return check(api, true); },
    async remove(_, api) { await api.secrets.revoke({ id }); return check(api, false); },
    async missing(_, api) { return check(api, false); },
};
