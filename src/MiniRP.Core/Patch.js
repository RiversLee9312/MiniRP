// Pure transformations. All offsets refer to the original input.
function createPatch() {
    function bytes(value, label) {
        if (value instanceof Uint8Array) return value;
        if (value instanceof ArrayBuffer) return new Uint8Array(value);
        throw new TypeError(label + " must be Uint8Array or ArrayBuffer.");
    }
    function apply(source, edits, binary) {
        if (!Array.isArray(edits)) throw new TypeError("Expected an array of edits.");
        const empty = binary ? new Uint8Array(0) : "";
        const convert = (v, label) => binary ? bytes(v, label) : typeof v === "string" ? v : (() => { throw new TypeError(label + " must be a string."); })();
        const length = source.length;
        const equalAt = (pos, value) => {
            if (pos + value.length > length) return false;
            for (let i = 0; i < value.length; i++) if (source[pos + i] !== value[i]) return false;
            return true;
        };
        const ranges = [];
        for (const edit of edits) {
            if (!edit || typeof edit !== "object" || Array.isArray(edit)) throw new TypeError("Expected an edit object.");
            const value = edit.replace === undefined ? empty : convert(edit.replace, "replace");
            if (edit.find !== undefined) {
                if (edit.start !== undefined || edit.end !== undefined || edit.expect !== undefined)
                    throw new TypeError("A match edit cannot have a range or expect.");
                if (edit.all !== undefined && typeof edit.all !== "boolean") throw new TypeError("all must be boolean.");
                const needle = convert(edit.find, "find");
                if (!needle.length) throw new RangeError("find must not be empty.");
                const matches = [];
                for (let i = 0; i <= length - needle.length; i++) if (equalAt(i, needle)) matches.push(i);
                if (!matches.length || !edit.all && matches.length !== 1) throw new Error("Expected a matching occurrence" + (edit.all ? "." : " exactly once."));
                for (const start of matches) ranges.push({ start, end: start + needle.length, value });
            } else {
                if (edit.all !== undefined) throw new TypeError("all requires find.");
                const { start, end } = edit;
                if (!Number.isSafeInteger(start) || !Number.isSafeInteger(end) || start < 0 || end < start || end > length)
                    throw new RangeError("Invalid edit range.");
                if (edit.expect !== undefined) {
                    const expected = convert(edit.expect, "expect");
                    if (expected.length !== end - start || !equalAt(start, expected)) throw new Error("Range does not match expect.");
                }
                ranges.push({ start, end, value });
            }
        }
        ranges.sort((a, b) => a.start - b.start || a.end - b.end);
        for (let i = 1; i < ranges.length; i++) {
            const a = ranges[i - 1], b = ranges[i];
            if (b.start < a.end || b.start === a.start) throw new RangeError("Edit ranges conflict.");
        }
        if (!binary) {
            let result = "", cursor = 0;
            for (const range of ranges) { result += source.slice(cursor, range.start) + range.value; cursor = range.end; }
            return result + source.slice(cursor);
        }
        let size = length;
        for (const range of ranges) size += range.value.length - (range.end - range.start);
        const result = new Uint8Array(size);
        let cursor = 0, output = 0;
        for (const range of ranges) {
            const prefix = source.subarray(cursor, range.start);
            result.set(prefix, output); output += prefix.length;
            result.set(range.value, output); output += range.value.length;
            cursor = range.end;
        }
        result.set(source.subarray(cursor), output);
        return result;
    }
    return Object.freeze({
        string(source, edits) {
            if (typeof source !== "string") throw new TypeError("source must be a string.");
            return apply(source, edits, false);
        },
        async blob(source, edits) {
            const isBlob = typeof Blob !== "undefined" && source instanceof Blob;
            const input = isBlob ? new Uint8Array(await source.arrayBuffer()) : bytes(source, "source");
            if (!Array.isArray(edits)) throw new TypeError("Expected an array of edits.");
            const normalized = [];
            for (const edit of edits) {
                if (!edit || typeof edit !== "object" || Array.isArray(edit)) throw new TypeError("Expected an edit object.");
                const copy = { ...edit };
                for (const key of ["find", "replace", "expect"]) {
                    if (typeof Blob !== "undefined" && copy[key] instanceof Blob)
                        copy[key] = new Uint8Array(await copy[key].arrayBuffer());
                }
                normalized.push(copy);
            }
            const result = apply(input, normalized, true);
            return isBlob ? new Blob([result], { type: source.type }) : source instanceof ArrayBuffer ? result.buffer : result;
        }
    });
}

// Files and Assets are delegated to the host; in-memory values never leave the VM.
function createRipgrep(remote) {
    const patch = createPatch();
    function target(args) {
        if (!args || typeof args !== "object") throw new TypeError("Expected search or replace options.");
        const names = ["string", "blob", "asset", "path"].filter(name => args[name] !== undefined);
        if (names.length !== 1) throw new TypeError("Supply exactly one source key: string, blob, asset or path. For a Library use {asset: url, pattern: 'term'}.");
        return names[0];
    }
    async function read(value) {
        const blob = typeof Blob !== "undefined" && value instanceof Blob;
        if (blob) return new Uint8Array(await value.arrayBuffer());
        if (value instanceof Uint8Array) return value;
        if (value instanceof ArrayBuffer) return new Uint8Array(value);
        throw new TypeError("Expected Blob, Uint8Array or ArrayBuffer.");
    }
    function byteString(input) {
        let result = "";
        for (let offset = 0; offset < input.length; offset += 8192) {
            let part = "";
            for (let i = offset; i < Math.min(offset + 8192, input.length); i++) part += String.fromCharCode(input[i]);
            result += part;
        }
        return result;
    }
    function binary(text) {
        const out = new Uint8Array(text.length);
        for (let i = 0; i < text.length; i++) out[i] = text.charCodeAt(i);
        return out;
    }
    function limits(args) {
        const limit = args.limit === undefined ? 100 : args.limit;
        const offset = args.offset === undefined ? 0 : args.offset;
        if (!Number.isSafeInteger(limit) || limit < 1 || limit > 10000 || !Number.isSafeInteger(offset) || offset < 0)
            throw new RangeError("Invalid search pagination.");
        return {limit, offset};
    }
    async function sourceText(kind, value) {
        if (kind === "string") {
            if (typeof value !== "string") throw new TypeError("Expected a string source.");
            return {text:value, binary:false};
        }
        const data = await read(value);
        return {text:byteString(data), binary:true};
    }
    async function patternText(value, binarySource) {
        if (typeof value === "string") return value;
        if (!binarySource) throw new TypeError("Text patterns must be strings.");
        return byteString(await read(value));
    }
    function scan(text, pattern, regex, sensitive, page, overlap = false) {
        if (!pattern.length || pattern.length > 1048576) throw new RangeError("Pattern must contain 1 to 1,048,576 units.");
        const escaped = regex ? pattern : pattern.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
        const expression = new RegExp(escaped, "g" + (sensitive === false ? "i" : ""));
        const matches = [];
        let total = 0;
        for (;;) {
            const match = expression.exec(text);
            if (!match) break;
            if (!page || total >= page.offset && matches.length < page.limit) matches.push(match);
            total++;
            if (overlap) expression.lastIndex = match.index + 1;
            else if (!match[0].length) expression.lastIndex++;
            if (expression.lastIndex > text.length) break;
        }
        matches.total = total;
        return matches;
    }
    async function search(args) {
        const kind = target(args);
        if (kind === "asset" || kind === "path") return await remote("search", args);
        for (const key of ["regex", "caseSensitive"]) if (args[key] !== undefined && typeof args[key] !== "boolean")
            throw new TypeError(key + " must be boolean.");
        const {limit, offset} = limits(args);
        const source = await sourceText(kind, args[kind]);
        const pattern = await patternText(args.pattern, source.binary);
        for (const field of ["before", "after"]) if (args[field] !== undefined &&
            (!Number.isSafeInteger(args[field]) || args[field] < 0 || args[field] > 1000)) throw new RangeError("Invalid context size.");
        const found = scan(source.text, pattern, args.regex === true, args.caseSensitive, {offset, limit});
        const count = found.total;
        const mode = args.mode || "matches";
        if (!["matches", "files", "count"].includes(mode)) throw new TypeError("Invalid search mode.");
        let line = 1, lineStart = 0, newline = source.text.indexOf("\n");
        const matches = mode === "matches" ? found.map(match => {
            const start = match.index, end = start + match[0].length;
            while (newline >= 0 && newline < start) {
                line++;
                lineStart = newline + 1;
                newline = source.text.indexOf("\n", lineStart);
            }
            const result = {start, end, line, column: start - lineStart + 1,
                match: source.binary ? binary(match[0]) : match[0]};
            if (match.length > 1) result.groups = Array.from(match.slice(1), value =>
                value === undefined ? null : source.binary ? binary(value) : value);
            if (match.groups) {
                result.namedGroups = {};
                for (const [name, value] of Object.entries(match.groups))
                    result.namedGroups[name] = value === undefined ? null : source.binary ? binary(value) : value;
            }
            if (args.before || args.after) {
                const row = value => source.binary ? binary(value) : value;
                result.before = [];
                result.after = [];
                let first = lineStart;
                for (let i = 0; i < args.before && first > 0; i++) {
                    const stop = first - 1;
                    first = stop === 0 ? 0 : source.text.lastIndexOf("\n", stop - 1) + 1;
                    result.before.push(row(source.text.slice(first, stop)));
                }
                result.before.reverse();
                let last = Math.max(start, end - 1);
                for (let i = 0; i < args.after; i++) {
                    const next = source.text.indexOf("\n", last);
                    if (next < 0) break;
                    last = source.text.indexOf("\n", next + 1);
                    result.after.push(row(source.text.slice(next + 1, last < 0 ? source.text.length : last)));
                    if (last < 0) break;
                }
            }
            return result;
        }) : [];
        return {matches, total: count, ...(mode === "files" ? {files: count && offset === 0 ? [{count}] : [], fileCount: count ? 1 : 0} : {}),
            ...(mode === "matches" && offset + matches.length < count ? {nextOffset: offset + matches.length} : {})};
    }
    async function replace(args) {
        const kind = target(args);
        if (kind === "asset" || kind === "path") return await remote("replace", args);
        if (args.dryRun !== undefined && typeof args.dryRun !== "boolean") throw new TypeError("dryRun must be boolean.");
        if (!Array.isArray(args.edits)) throw new TypeError("Expected an array of edits.");
        const needsFind = args.edits.some(edit => edit && edit.find !== undefined);
        const source = needsFind ? await sourceText(kind, args[kind]) : {binary:kind === "blob"};
        const expanded = [];
        let changes = 0;
        for (const edit of args.edits) {
            if (!edit || typeof edit !== "object") throw new TypeError("Expected an edit object.");
            if (edit.regex !== undefined && typeof edit.regex !== "boolean" ||
                edit.caseSensitive !== undefined && typeof edit.caseSensitive !== "boolean")
                throw new TypeError("regex and caseSensitive must be boolean.");
            if (edit.find === undefined && (edit.regex !== undefined || edit.caseSensitive !== undefined))
                throw new TypeError("regex and caseSensitive require find.");
            if (edit.find !== undefined && edit.regex !== true && edit.caseSensitive === false) {
                if (edit.start !== undefined || edit.end !== undefined || edit.expect !== undefined ||
                    edit.all !== undefined && typeof edit.all !== "boolean") throw new TypeError("Invalid match edit.");
                const needle = await patternText(edit.find, source.binary);
                const matches = scan(source.text, needle, false, false, undefined, true);
                if (!matches.length || !edit.all && matches.length !== 1) throw new Error("Expected a matching occurrence exactly once.");
                for (const match of matches) {
                    expanded.push({start: match.index, end: match.index + match[0].length, replace: edit.replace});
                    changes++;
                }
                continue;
            }
            if (edit.regex === true) {
                if (edit.all !== undefined && typeof edit.all !== "boolean" ||
                    edit.caseSensitive !== undefined && typeof edit.caseSensitive !== "boolean")
                    throw new TypeError("all and caseSensitive must be boolean.");
                if (edit.find === undefined || edit.start !== undefined || edit.end !== undefined || edit.expect !== undefined)
                    throw new TypeError("Regex edits require find and cannot have a range.");
                const needle = await patternText(edit.find, source.binary);
                const replacement = edit.replace === undefined ? "" : await patternText(edit.replace, source.binary);
                const matches = scan(source.text, needle, true, edit.caseSensitive);
                if (!matches.length || !edit.all && matches.length !== 1) throw new Error("Expected a matching occurrence exactly once.");
                for (const match of matches) {
                    const value = replacement.replace(/\$([$&`']|0[1-9]|[1-9][0-9]?|<[^>]+>)/g, (token, index) => {
                        if (index === "$") return "$";
                        if (index === "&") return match[0];
                        if (index === "`") return source.text.slice(0, match.index);
                        if (index === "'") return source.text.slice(match.index + match[0].length);
                        if (index[0] === "<") return match.groups ? (match.groups[index.slice(1, -1)] ?? "") : token;
                        const i = Number(index);
                        if (i < match.length) return match[i] ?? "";
                        const first = Number(index[0]);
                        return index.length === 2 && first > 0 && first < match.length ? (match[first] ?? "") + index[1] : token;
                    });
                    expanded.push({start:match.index,end:match.index+match[0].length,replace:source.binary ? binary(value) : value});
                    changes++;
                }
            } else {
                expanded.push(edit);
                if (edit.find !== undefined) {
                    const needle = await patternText(edit.find, source.binary);
                    if (!needle.length || needle.length > 1048576) throw new RangeError("find must contain 1 to 1,048,576 units.");
                    for (let at = source.text.indexOf(needle); at !== -1; at = source.text.indexOf(needle, at + 1)) changes++;
                } else changes++;
            }
        }
        const value = kind === "string" ? patch.string(args.string, expanded) : await patch.blob(args.blob, expanded);
        return {changes, ...(args.dryRun ? {} : {value})};
    }
    return Object.freeze({search, replace});
}
