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
