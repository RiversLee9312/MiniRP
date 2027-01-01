// Add assignment and deletion hooks for data records owned by a Library scope.
export function mutableRecordGlobals(source, replace) {
    source = replace(source, "get, Obj, readonly,", "get, Obj, readonly, isPlainObject, watchRecord,");
    return replace(source, '    ...Object.fromEntries(errorTypes.map((type) => [type, (ctx) => errorGlobal(type, ctx)])),', `
    ...Object.fromEntries(errorTypes.map((type) => [type, (ctx) => errorGlobal(type, ctx)])),
    __minirpWatchRecord: (ctx) => fn(ctx.builtins, "__minirpWatchRecord", 2, (_, [target, handler]) => {
        if (!isPlainObject(target) || !(handler instanceof Callable)) throw typeError("Expected a data record and an edit handler.");
        const update = watchRecord(target, handler);
        return fn(ctx.builtins, "updateRecord", 3, (_, args) => update(args));
    }),`);
}

export function mutableRecordObjects(source, replace) {
    source = replace(source, "export const set = (target, key, value) => {", `const recordWatchers = new WeakMap();
export const isWatchedRecord = target => recordWatchers.has(target);
export const watchRecord = (target, handler) => {
    if (isWatchedRecord(target) || !target.extensible) throw typeError("This data record cannot be watched.");
    recordWatchers.set(target, handler);
    // Object.assign already delegates to its interpreted path for record writes with callbacks.
    target.hasProgramAccessors = true;
    return args => {
        if (args.length === 0) {
            recordWatchers.delete(target);
            target.extensible = false;
            for (const slot of target.props.values()) {
                slot.configurable = false;
                if ("value" in slot) slot.writable = false;
            }
            return;
        }
        const [key, removeValue, value] = args;
        if (removeValue) remove(target, key);
        else define(target, key, value);
    };
};
export const watchedRecordEdit = (target, key, removeValue) => {
    const handler = recordWatchers.get(target);
    return handler === undefined ? undefined : new BoundFn(handler.proto, handler, target,
        [canonical(key), removeValue], "editRecord", 1);
};
export const set = (target, key, value) => {
    const observed = watchedRecordEdit(target, key, false);
    if (observed !== undefined) return observed;`);
    return replace(source, "export const defineOwnProperty = (target, key, desc) => {", `export const defineOwnProperty = (target, key, desc) => {
    if (isWatchedRecord(target)) throw typeError("Assign or delete Library schema properties directly.");`);
}

export function mutableRecordObjectMethods(source, replace) {
    source = replace(source, "parseArrayIndex, record,", "parseArrayIndex, record, isWatchedRecord,");
    return replace(source, "    changed(value);\n    value.extensible = false;", `    if (isWatchedRecord(value)) throw typeError("Use schema() for an immutable Library schema.");
    changed(value);
    value.extensible = false;`);
}

export function mutableRecordVm(source, replace) {
    source = replace(source, "PromiseObj, readonly, remove,", "PromiseObj, readonly, remove, watchedRecordEdit,");
    source = replace(source, "    execDeleteProp(fcode, o, key, pc) {\n        const site = fcode.siteAt(pc);", `    execDeleteProp(frame, o, key, pc, sp) {
        const site = frame.code.siteAt(pc);`);
    source = replace(source, `        if (remove(ref.target, ref.key))
            return true;
        throw typeError(\`Cannot delete property '\${String(ref.key)}'.\`, site);`, `        const observer = watchedRecordEdit(ref.target, ref.key, true);
        if (observer !== undefined) {
            frame.sp = sp - 1;
            this.pushInternalCall("$vmSet", [observer, ref.target, true], site);
            return true;
        }
        if (!remove(ref.target, ref.key)) throw typeError(\`Cannot delete property '\${String(ref.key)}'.\`, site);
        frame.regs[sp - 1] = true;
        frame.sp = sp;
        return false;`);
    source = replace(source, `        frame.regs[sp - 1] = this.execDeleteProp(frame.code, o, propertyKey(keyVal), pc);
        frame.sp = sp;
        return false;`, `        return this.execDeleteProp(frame, o, propertyKey(keyVal), pc, sp);`);
    return replace(source, `                regs[sp - 1] = this.execDeleteProp(fcode, regs[sp - 1], consts[bx], pc);`,
        `                if (this.execDeleteProp(frame, regs[sp - 1], consts[bx], pc, sp)) return -1;`);
}
