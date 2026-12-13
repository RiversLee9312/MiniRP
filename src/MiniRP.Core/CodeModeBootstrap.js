(() => {
    "use strict";
    const parse = JSON.parse;
    const stringify = JSON.stringify;
    const freeze = Object.freeze;
    const makeObject = () => Object.create(null);
    const requests = [];
    const pending = new Map();
    const diagnostics = new Map();
    const flowRequests = [];
    const reads = new Map();
    const read = __minirpAsync(([url, mode, reader]) => new Promise((resolve, reject) => {
        const serial = ++id;
        reads.set(serial, {resolve, reject});
        flowRequests.push({id: serial, url, mode, reader});
    }));
    let key;
    let id = 0;
    let done = false;
    let result;
    let error;
    let failure;

    async function call(skill, name, args) {
        if (done) throw new Error("This program has already finished.");
        const request = parse(stringify({ id: ++id, skill, name, args }));
        return await new Promise((resolve, reject) => {
            pending.set(request.id, { resolve, reject });
            requests.push(request);
        });
    }

    async function main(encoded) {
        try {
            const { skills: docs, code } = parse(encoded);
            const skills = makeObject();
            const services = new Map();
            for (const [id, skill] of Object.entries(docs)) {
                if (id === "codemode") continue;
                const functions = makeObject();
                for (const { name } of skill.methods ?? skill.tools)
                    functions[name] = __minirpAsync(([args = {}]) => call(id, name, args));
                skills[id] = freeze(functions);
                if (skill.service) services.set(skill.service, skills[id]);
            }
            const actions = freeze({ stub: __minirpSync(([url]) => {
                if (!services.has(url)) throw new Error("Activate an authorized Skill for this service.");
                return services.get(url);
            }) });
            const subscription = method => __minirpAsync(([source]) =>
                call("communications", method, { hook: typeof source === "string" ? source : source.url }));
            const hooks = freeze({ watch: subscription("watch"), unwatch: subscription("unwatch") });
            const inspect = __minirpAsync(async ([id]) => {
                if (id === undefined) return Object.keys(docs);
                if (!Object.hasOwn(docs, id)) throw new Error("Activate the skill before inspecting it: " + id);
                const info = parse(stringify(docs[id]));
                delete info.methods;
                delete info.hooks;
                return info;
            });
            const surface = { skills: freeze(skills), inspect_skill: inspect, require: undefined };
            const streams = Object.values(docs).some(skill => skill.hooks);
            if (streams) {
                const fields = new Map(Object.values(docs).filter(s => s.service).map(s => [s.service, s.hooks ?? {}]));
                surface.__stub = actions.stub;
                surface.__fields = __minirpSync(([url]) => fields.get(url) ?? {});
                surface.__read = read;
                surface.__watch = hooks.watch;
                surface.__unwatch = hooks.unwatch;
            } else Object.assign(surface, { actions, hooks });
            const runtime = __minirpRuntime(surface);
            const outcome = await runtime.execute(streams ? __minirpProgram(code) : code, { runId: key });
            if (!outcome.ok) {
                // PsychoScript flattens unhandled exceptions to text. Only forward diagnostics
                // previously returned by this run's host, never a script-supplied object.
                error = outcome.error.message;
                const name = error.split(":", 1)[0];
                const diagnostic = diagnostics.get(name);
                if (diagnostic && error.startsWith(name + ": " + diagnostic.message)) failure = diagnostic.result;
                return;
            }
            result = outcome.value;
            if (pending.size) throw new Error("Await all tool calls before returning from the script.");
        } catch (problem) {
            error = String(problem?.message ?? problem);
        } finally { done = true; }
    }

    function requireRun(run) {
        if (run !== key) throw new Error("The program is unavailable.");
    }

    Object.defineProperty(globalThis, "__minirp", { value: freeze({
        start(run, payload) {
            if (key !== undefined) throw new Error("The program was already started.");
            key = run;
            void main(payload);
        },
        reply(run, payload) {
            requireRun(run);
            const reply = parse(payload);
            if (reply.flow) {
                const reader = reads.get(reply.flow);
                if (!reader) throw new Error("Unknown flow read.");
                reads.delete(reply.flow);
                if (reply.error) reader.reject(new Error(reply.error));
                else reader.resolve(reply);
                return;
            }
            const resume = pending.get(reply.id);
            if (!resume) throw new Error("Unknown tool call result.");
            pending.delete(reply.id);
            if (reply.result?.diagnostic) {
                const issue = new Error(reply.result.error || reply.result.diagnostic.code || "Skill failed");
                issue.name = "SkillError" + reply.id;
                diagnostics.set(issue.name, { message: issue.message, result: reply.result });
                issue.toolResult = reply.result;
                resume.reject(issue);
            } else resume.resolve(reply.result);
        },
        poll(run) {
            requireRun(run);
            return stringify(done ? { done, result, error, failure } : { requests: requests.splice(0), flows: flowRequests.splice(0) });
        }
    }) });
})();
