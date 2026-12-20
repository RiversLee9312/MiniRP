// Both scripting hosts query their existing authorization context before binding a service.
const createSkillClient = (() => {
    const freeze = Object.freeze;
    const values = Object.values;
    function readonly(value) {
        if (value && typeof value === "object") {
            for (const child of values(value)) readonly(child);
            return freeze(value);
        }
        return value;
    }
    return function createSkillClient(list, inspect, bind, listActive) {
        const describe = async url => readonly(await inspect(url));
        const client = {
            async list() { return readonly(await list()); },
            inspect: describe,
            async open(url) { return bind(await describe(url)); }
        };
        if (listActive) client.listActive = async () => readonly(await listActive());
        return freeze(client);
    };
})();

// Both guests build the public object from the authorized member projection.
// A transport supplies implementations; it cannot add undeclared members or
// substitute an Action for a Hook. Keep the descriptors for local properties.
function createSkillStub(names, descriptor, hooks, bindHook) {
    const client = Object.create(null);
    for (const name of names) {
        const member = descriptor(name);
        if (!member || Object.hasOwn(client, name)) throw new Error("Invalid Skill member: " + name);
        Object.defineProperty(client, name, member);
    }
    for (const [name, url] of Object.entries(hooks ?? {})) {
        if (Object.hasOwn(client, name)) throw new Error("Conflicting Skill Hook: " + name);
        Object.defineProperty(client, name, { value: bindHook(url), enumerable: true });
    }
    return Object.freeze(client);
}
