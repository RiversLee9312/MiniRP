(() => {
    "use strict";
    const parse = JSON.parse;
    const stringify = JSON.stringify;
    const freeze = Object.freeze;
    const makeObject = () => Object.create(null);
    const requests = [];
    const pending = new Map();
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
            const docs = parse(encoded);
            const skills = makeObject();
            for (const [id, skill] of Object.entries(docs)) {
                if (id === "codemode") continue;
                const functions = makeObject();
                for (const tool of skill.tools) {
                    const name = tool.name;
                    functions[name] = async (args = {}) => await call(id, name, args);
                }
                skills[id] = freeze(functions);
            }
            const inspect = async id => {
                if (id === undefined) return Object.keys(docs);
                if (!Object.hasOwn(docs, id)) throw new Error("Activate the skill before inspecting it: " + id);
                return parse(stringify(docs[id]));
            };
            result = parse(stringify(await globalThis.__minirp_program(freeze(skills), inspect) ?? null));
            if (pending.size) throw new Error("Await all tool calls before returning from the script.");
        } catch (problem) {
            failure = problem?.toolResult;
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
            const resume = pending.get(reply.id);
            if (!resume) throw new Error("Unknown tool call result.");
            pending.delete(reply.id);
            if (reply.result?.diagnostic) {
                const issue = new Error(reply.result.error);
                issue.toolResult = reply.result;
                resume.reject(issue);
            } else resume.resolve(reply.result);
        },
        poll(run) {
            requireRun(run);
            return stringify(done ? { done, result, error, failure } : { requests: requests.splice(0) });
        }
    }) });
})();
