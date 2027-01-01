// Public expression builders are shared by Code Mode and plugin isolates.
// A plan is data. Evaluation never interpolates source text or runs a callback.
function createExpressions() {
    const freeze = Object.freeze;
    const safe = name => {
        if (typeof name !== "string" || !name || ["__proto__", "prototype", "constructor"].includes(name))
            throw new TypeError("Invalid field name.");
        return name;
    };
    const expression = value => value instanceof Expression ? value.node : freeze({ op: "literal", value });
    const samples = new WeakMap();
    class Expression {
        constructor(node, sample) {
            this.node = freeze(node);
            if (sample !== undefined) samples.set(this, sample);
            freeze(this);
        }
        itemTemplate(sample = samples.get(this)) {
            const source = this.node;
            return template(sample, (name, value) => new Expression({ op: "member", source, name }, value));
        }
        not() { return new Expression({ op: "not", left: this.node }); }
        cosineSimilarity(vector) {
            const operand = vector && typeof vector === "object" && Number.isSafeInteger(vector.length) && vector.length >= 0
                ? freeze(Array.from(vector)) : vector;
            return new Expression({ op: "cosineSimilarity", left: this.node, right: expression(operand) });
        }
    }
    const fold = value => value.replace(/\r\n/g, "\n").normalize("NFKC").toLowerCase();
    function matchesText(value, query, wholeItem) {
        if (typeof query !== "string") throw new TypeError("Expected a search phrase.");
        if (query.length === 0 || value == null) return false;
        if (typeof value === "string") return fold(wholeItem ? value + "\n" : value).includes(fold(query));
        if (!wholeItem) return false;
        const parts = [];
        const ancestors = new Set();
        const pending = [{ item: value }];
        while (pending.length) {
            const { item, leave } = pending.pop();
            if (leave) {
                ancestors.delete(item);
                continue;
            }
            if (typeof item === "string") {
                parts.push(item, "\n");
            } else if (item && typeof item === "object" && !ancestors.has(item) && !Object.hasOwn(item, "$minirpBinary")) {
                ancestors.add(item);
                pending.push({ item, leave: true });
                const children = Object.values(item);
                for (let i = children.length - 1; i >= 0; i--) pending.push({ item: children[i] });
            }
        }
        return fold(parts.join("")).includes(fold(query));
    }
    function cosineSimilarity(left, right) {
        if (left == null || right == null) return null;
        function norm(vector) {
            if (!Array.isArray(vector) && !ArrayBuffer.isView(vector)) throw new TypeError("Expected a vector.");
            if (!Number.isInteger(vector.length) || vector.length === 0) throw new TypeError("Expected a nonempty vector.");
            let max = 0;
            for (const component of vector) {
                if (!Number.isFinite(component)) throw new TypeError("Expected finite vector components.");
                max = Math.max(max, Math.abs(component));
            }
            if (max === 0) throw new RangeError("A zero vector has no cosine similarity.");
            let sum = 0;
            for (const component of vector) sum += (component / max) ** 2;
            return { max, length: Math.sqrt(sum) };
        }
        const a = norm(left), b = norm(right);
        if (left.length !== right.length) throw new RangeError("Vector size mismatch.");
        let dot = 0;
        for (let i = 0; i < left.length; i++) dot += (left[i] / a.max) * (right[i] / b.max);
        return dot / (a.length * b.length);
    }
    const operators = {
        eq: (a,b) => a === b, ne: (a,b) => a !== b,
        lt: (a,b) => a < b, lte: (a,b) => a <= b, gt: (a,b) => a > b, gte: (a,b) => a >= b,
        and: (a,b) => a === true && b === true, or: (a,b) => a === true || b === true,
        add: (a,b) => a + b, sub: (a,b) => a - b, mul: (a,b) => a * b, div: (a,b) => a / b,
        contains: (a,b) => Array.isArray(a) ? a.includes(b) : typeof a === "string" && typeof b === "string" && a.includes(b),
        startsWith: (a,b) => typeof a === "string" && typeof b === "string" && a.startsWith(b),
        endsWith: (a,b) => typeof a === "string" && typeof b === "string" && a.endsWith(b),
        cosineSimilarity
    };
    for (const op of [...Object.keys(operators), "matchesText"]) {
        if (op === "cosineSimilarity") continue;
        Expression.prototype[op] = function(value) {
            if (op === "matchesText" && typeof value !== "string") throw new TypeError("Expected a search phrase.");
            return new Expression({ op, left: this.node, right: expression(value) });
        };
    }
    function evaluate(node, item, key) {
        switch (node.op) {
            case "key": return key;
            case "value": return item;
            case "literal": return node.value;
            case "field": return typeof item?.readField === "function" ? item.readField(node.name) : item?.[node.name];
            case "member": {
                const source = evaluate(node.source, item, key);
                return source && Object.hasOwn(source, node.name) ? source[node.name] : undefined;
            }
            case "not": return evaluate(node.left, item, key) !== true;
            case "matchesText": return matchesText(evaluate(node.left, item, key), node.right.value, node.left.op === "value");
            default: return operators[node.op](evaluate(node.left, item, key), evaluate(node.right, item, key));
        }
    }
    function template(fields, reference = (name, value) => new Expression({ op: "field", name }, value)) {
        const result = Object.create(null);
        if (fields && typeof fields === "object")
            for (const name of Object.keys(fields)) result[safe(name)] = reference(name, Object.getOwnPropertyDescriptor(fields, name)?.value);
        return freeze(result);
    }
    // A constant cannot authorize a collection write, even inside an or/not.
    function predicate(node) {
        switch (node?.op) {
            case "and": case "or": return predicate(node.left) && predicate(node.right);
            case "not": return predicate(node.left);
            case "field": return true;
            case "member": return referencesItem(node);
            case "eq": case "ne": case "lt": case "lte": case "gt": case "gte":
            case "contains": case "startsWith": case "endsWith": case "matchesText":
                return referencesItem(node.left) || referencesItem(node.right);
            default: return false;
        }
    }
    function referencesItem(node) {
        return node != null && (["field", "key", "value"].includes(node.op) ||
            referencesItem(node.source) || referencesItem(node.left) || referencesItem(node.right));
    }
    const range = n => {
        if (!Number.isSafeInteger(n) || n < 0) throw new RangeError("Expected a non-negative page size or offset.");
        return n;
    };
    const tails = new WeakMap();
    const plans = new WeakMap();
    const selectorToken = {};
    const withStage = (stage, previous) => new Selector(stage, previous, selectorToken);
    function fromPlan(plan) {
        const pending = [plan];
        while (pending.length) {
            const item = pending.pop();
            if (!item || typeof item !== "object" || Object.isFrozen(item)) continue;
            for (const value of Object.values(item)) pending.push(value);
            freeze(item);
        }
        let selector;
        for (const stage of plan.stages) selector = withStage(stage, tails.get(selector));
        return selector ?? new Selector();
    }
    function stages(tail) {
        const result = [];
        for (; tail; tail = tail.previous) result.push(tail.stage);
        return result.reverse();
    }
    class Selector {
        constructor(stage = { where: freeze([]), order: freeze([]), offset: 0 }, previous, token) {
            if (arguments.length > 0 && token !== selectorToken)
                throw new TypeError("Create a Selector using its builder methods.");
            tails.set(this, { stage: freeze(stage), previous });
            freeze(this);
        }
        get plan() {
            if (!plans.has(this)) plans.set(this, freeze({ stages: freeze(stages(tails.get(this))) }));
            return plans.get(this);
        }
        static itemTemplate(collection) {
            if (typeof collection.itemTemplate === "function") return collection.itemTemplate();
            const sample = Array.isArray(collection) ? collection[0] : collection[Object.keys(collection)[0]];
            return typeof sample?.itemTemplate === "function" ? sample.itemTemplate() : template(sample ?? {});
        }
        static field(name) { return new Expression({ op: "field", name: safe(name) }); }
        static key() { return new Expression({ op: "key" }); }
        static value() { return new Expression({ op: "value" }); }
        static all() { return new Selector(); }
        static where(condition) { return new Selector().where(condition); }
        where(condition) {
            if (!(condition instanceof Expression) || !predicate(condition.node))
                throw new TypeError("where requires a predicate expression.");
            const { stage, previous } = tails.get(this);
            return withStage({ ...stage, where: freeze([...stage.where, condition.node]) }, previous);
        }
        orderBy(field, direction = "asc") {
            if (!(field instanceof Expression) || !["asc", "desc"].includes(direction)) throw new TypeError("Invalid ordering.");
            const { stage, previous } = tails.get(this);
            return withStage({ ...stage, order: freeze([...stage.order, freeze({ field: field.node, direction })]) }, previous);
        }
        offset(count) {
            const { stage, previous } = tails.get(this);
            return withStage({ ...stage, offset: range(count) }, previous);
        }
        limit(count) {
            const { stage, previous } = tails.get(this);
            return withStage({ ...stage, limit: range(count) }, previous);
        }
        async eligible(item) { return this.plan.stages.every(p => p.where.every(node => evaluate(node, item) === true)); }
        select(collection) {
            if (typeof collection.select === "function") {
                const view = collection.select(this);
                if (views.has(view)) return view;
                if (typeof view?.result !== "function") throw new TypeError("Expected a lazy Selection.");
                return new Selection(collection, this, projection => view.result(projection));
            }
            return new Selection(collection, this);
        }
    }

    // Keep the original keys across stages so a write addresses the same
    // items as a read, even after earlier pages or sorts.
    function entries(source, plan) {
        const rows = Object.keys(source).map(key => [Array.isArray(source) ? +key : key, source[key]]);
        return plan.stages.reduce(selectRows, rows);
    }
    function selectRows(input, plan) {
        const rows = plan.where.length ? input.filter(([key, item]) => plan.where.every(node => evaluate(node, item, key) === true)) : input;
        if (plan.order.length) rows.sort(([a,x], [b,y]) => {
            for (const {field, direction} of plan.order) {
                const left = evaluate(field,x,a), right = evaluate(field,y,b);
                const sign = direction === "desc" ? -1 : 1;
                if (left == null || right == null) {
                    if (left == null && right != null) return -sign;
                    if (left != null && right == null) return sign;
                    continue;
                }
                if (left < right) return -sign;
                if (left > right) return sign;
            }
            return 0;
        });
        return plan.offset || plan.limit != null ? rows.slice(plan.offset, plan.limit == null ? undefined : plan.offset + plan.limit) : rows;
    }
    const views = new WeakMap();
    class Selection {
        constructor(source, selector, resolve) {
            views.set(this, { source, selector, resolve });
            freeze(this);
        }
        itemTemplate() { return Selector.itemTemplate(views.get(this).source); }
        select(selector) {
            const view = views.get(this);
            if (!tails.has(selector)) throw new TypeError("Invalid Selector.");
            let tail = tails.get(view.selector);
            for (const stage of selector.plan.stages) tail = { stage, previous: tail };
            return withStage(tail.stage, tail.previous).select(view.source);
        }
        async result(projection) {
            const { source, selector, resolve } = views.get(this);
            const fields = projection === undefined ? undefined : describeProjection(projection);
            if (resolve) return resolve(projection, fields);
            const rows = entries(source, selector.plan);
            const projected = fields === undefined ? rows : rows.map(([key, item]) =>
                [key, Object.fromEntries(Object.entries(fields).map(([name, node]) => [name, evaluate(node, item, key) ?? null]))]);
            return Array.isArray(source) ? projected.map(pair => pair[1]) : Object.fromEntries(projected);
        }
    }
    function describeProjection(projection) {
        if (!projection || typeof projection !== "object" || Array.isArray(projection))
            throw new TypeError("Expected named projection expressions.");
        return Object.fromEntries(Object.entries(projection).map(([name, value]) => {
            if (!(value instanceof Expression)) throw new TypeError("Expected a projection expression.");
            return [safe(name), value.node];
        }));
    }

    class Transform {
        constructor(steps) { this.steps = freeze(steps); freeze(this); }
        static insert(value, key) { return new Transform([freeze({ op: "insert", value, ...(key === undefined ? {} : { key }) })]); }
        static delete() { return new Transform([freeze({ op: "delete" })]); }
        static set(field, value) { return new Transform([]).set(field, value); }
        set(field, value) {
            if (!(field instanceof Expression) || !["field","value"].includes(field.node.op) ||
                this.steps.some(step => step.op !== "set")) throw new TypeError("set requires a writable field or item.");
            return new Transform([...this.steps, freeze({ op: "set", field: field.node, value: expression(value) })]);
        }
        async apply(target, options = {}) {
            const selection = views.get(target);
            const source = selection ? selection.source : target;
            const selector = selection?.selector;
            const operation = this.steps[0]?.op;
            const isCollection = !!selection || Array.isArray(source) || typeof source?.apply === "function";
            if (typeof source?.select === "function" && typeof source.apply !== "function")
                throw new TypeError("This collection is read-only.");
            if (operation === "insert" && selection) throw new TypeError("Insert into a collection directly.");
            if (isCollection && operation !== "insert" && !selector?.plan.stages.some(p => p.where.length) && options.all !== true)
                throw new TypeError("Updates and deletes require where or { all: true }.");
            if (typeof source.apply === "function") return source.apply(this, selector, options);
            if (operation === "insert") {
                const { key, value } = this.steps[0];
                if (Array.isArray(source) && key === undefined) source.push(value);
                else {
                    safe(String(key));
                    if (key == null || Object.hasOwn(source, key)) throw new Error("Missing or duplicate item key.");
                    source[key] = value;
                }
                return 1;
            }
            if (operation === "delete" && !isCollection && options.all !== true)
                throw new TypeError("Delete requires a selection or { all: true }.");
            const rows = isCollection || options.all === true ? entries(source, (selector ?? Selector.all()).plan) : [[undefined, source]];
            if (operation === "delete") {
                if (Array.isArray(source)) for (const [key] of rows.sort((a,b) => b[0]-a[0])) source.splice(key, 1);
                else for (const [key] of rows) delete source[key];
            } else for (const [key, item] of rows) {
                let current = item;
                for (const step of this.steps) {
                    const value = evaluate(step.value, current, key);
                    if (step.field.op === "value") {
                        if (key === undefined) throw new TypeError("Use a collection to replace an entire item.");
                        current = source[key] = value;
                    } else if (typeof current.writeField === "function") current.writeField(step.field.name, value);
                    else current[safe(step.field.name)] = value;
                }
            }
            return rows.length;
        }
    }
    return { Selector, Transform, Selection, template, fromPlan };
}
const { Selector, Transform, Selection: LibrarySelection, template: libraryTemplate, fromPlan: librarySelector } = createExpressions();
