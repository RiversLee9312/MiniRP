// Adapt the VM's existing finally unwinding to lexical resource scopes. Keep
// lexical declarations in their original scope so persisted exec cells retain
// the same bindings and const semantics.
export function resourceCompiler(source, replace) {
    const edit = (from, to) => { source = replace(source, from, to) }
    edit('export const COMPILER_VERSION = 7;', 'export const COMPILER_VERSION = 8;')
    edit('    const compileVariableDeclaration = (node) => {', `    const usingDeclaration = node => node?.type === "VariableDeclaration" && (node.kind === "using" || node.kind === "await using");
    const registerResource = (slot, node) => {
        const valueSlot = allocSlot("%resource");
        builder.emit(Op.PUT_LOCAL, PutKind.INIT, valueSlot, idx(node), -1);
        builder.emit(Op.PUSH_UNDEF, 0, 0, idx(node), 1);
        builder.emit(Op.GET_INTRINSIC, 0, builder.constant("registerResource"), idx(node), 1);
        builder.emit(Op.GET_LOCAL, 0, slot, idx(node), 1);
        builder.emit(Op.GET_LOCAL, 0, valueSlot, idx(node), 1);
        builder.emit(Op.PUSH_BOOL, node.kind === "await using" ? 1 : 0, 0, idx(node), 1);
        builder.emit(Op.CALL, 3, 0, idx(node), -4);
    };
    const compileVariableDeclaration = (node, resourceSlot) => {`)
    edit('            compilePattern(decl.id, !isVar, !isVar, decl);', `            if (usingDeclaration(node)) registerResource(resourceSlot, node);
            compilePattern(decl.id, !isVar, !isVar, decl);`)
    edit('        for (const s of node.body)\n            compileStatement(s);\n    });\n    const compileIfStatement', `        compileStatements(node.body, node);
    });
    const compileIfStatement`)
    edit('    const compileForStatement = (node, labels) => {', `    const compileForStatement = (node, labels) => compileResourceScope(
        [node.init], node, slot => compileForLoop(node, labels, slot));
    const compileForLoop = (node, labels, resourceSlot) => {`)
    edit('            compileVariableDeclaration(node.init);', '            compileVariableDeclaration(node.init, resourceSlot);')
    // The iterator is closed after the per-iteration resource finishes, even
    // when unwinding a break, outer continue, return or throw.
    edit('        const bodyStart = builder.pc;\n        compileLoopBinding(node);\n        compileStatement(node.body);', `        const bodyStart = builder.pc;
        if (usingDeclaration(node.left)) {
            const resource = allocSlot("%iterationResource");
            builder.emit(Op.PUT_LOCAL, PutKind.INIT, resource, idx(node), -1);
            compileResourceScope([node.left], node, slot => {
                builder.emit(Op.GET_LOCAL, 0, resource, idx(node), 1);
                registerResource(slot, node.left);
                compileLoopBinding(node);
                compileStatement(node.body);
            });
        } else {
            compileLoopBinding(node);
            compileStatement(node.body);
        }`)
    edit('        // try/[catch]/finally with static tag routing (§3.5, C3)', `        compileFinally(node, () => {
            if (node.handler) compileTryCatch(node.block, node.handler, node);
            else compileBlockStatement(node.block);
        }, () => compileBlockStatement(node.finalizer));
    });
    const compileFinally = (node, body, finalize, captureCompletion = false) => {
        // try/[catch]/finally with static tag routing (§3.5, C3)`)
    edit('        const valSlot = allocSlot(`%fval${level}`);', `        const valSlot = allocSlot(\`%fval\${level}\`);
        if (captureCompletion) {
            builder.emit(Op.PUSH_UNDEF, 0, 0, idx(node), 1);
            builder.emit(Op.PUT_LOCAL, PutKind.INIT, valSlot, idx(node), -1);
        }`)
    edit('        if (node.handler)\n            compileTryCatch(node.block, node.handler, node);\n        else\n            compileBlockStatement(node.block);', '        body();')
    edit('        compileBlockStatement(node.finalizer);\n        const targets', '        finalize(tagSlot, valSlot);\n        const targets')
    edit('        builder.setFinally(level, tagSlot, valSlot, entryDepth, targets);\n    });', `        builder.setFinally(level, tagSlot, valSlot, entryDepth, targets);
    };
    const compileResourceScope = (declarations, node, body) => {
        const resources = declarations.filter(usingDeclaration);
        if (!resources.length) return body();
        const asynchronous = resources.some(declaration => declaration.kind === "await using");
        const slot = allocSlot("%resources");
        builder.emit(Op.NEW_ARRAY, 0, 0, idx(node), 1);
        builder.emit(Op.PUT_LOCAL, PutKind.INIT, slot, idx(node), -1);
        compileFinally(node, () => body(slot), (tag, value) => {
            builder.emit(Op.PUSH_UNDEF, 0, 0, idx(node), 1);
            builder.emit(Op.GET_INTRINSIC, 0, builder.constant("disposeResources"), idx(node), 1);
            builder.emit(Op.GET_LOCAL, 0, slot, idx(node), 1);
            builder.emit(Op.GET_LOCAL, 0, tag, idx(node), 1);
            builder.emit(Op.GET_LOCAL, 0, value, idx(node), 1);
            builder.emit(Op.CALL, 3, 0, idx(node), -4);
            if (asynchronous) {
                const noAwait = builder.newLabel(builder.depth);
                builder.emitJump(Op.JUMP_COND, CondKind.NULLISH, noAwait, idx(node), 0, 0);
                builder.emit(Op.AWAIT, 0, 0, idx(node), 0);
                builder.mark(noAwait);
            }
            builder.emit(Op.POP, 0, 0, idx(node), -1);
        }, true);
    };
    const compileStatements = (statements, node, tail) => compileResourceScope(statements, node, slot => {
        for (const statement of statements) {
            if (builder.depth < 0) break;
            if (usingDeclaration(statement)) compileVariableDeclaration(statement, slot);
            else compileStatement(statement);
        }
        if (tail && builder.depth >= 0) tail();
    });`)
    edit('        for (const s of prog.body)\n            if (s !== last || s.type !== "ExpressionStatement")\n                compileStatement(s);\n        if (last?.type === "ExpressionStatement") {\n            compileExpression(last.expression);', `        const hasResult = last?.type === "ExpressionStatement";
        const result = hasResult ? allocSlot("%programResult") : -1;
        compileStatements(hasResult ? prog.body.slice(0, -1) : prog.body, prog, hasResult ? () => {
            compileExpression(last.expression);
            builder.emit(Op.PUT_LOCAL, PutKind.INIT, result, idx(last), -1);
        } : undefined);
        if (hasResult) {
            builder.emit(Op.GET_LOCAL, 0, result, idx(last), 1);`)
    edit('            for (const s of body.body)\n                compileStatement(s);', '            compileStatements(body.body, body);')
    return source
}

export const resourcePrelude = `
function registerResource(stack, value, asynchronous) {
  if (value === null || value === undefined) {
    if (asynchronous) $ArraySet(stack, stack.length, [undefined, undefined, true, false])
    return value
  }
  if (typeof value !== "object" && typeof value !== "function") throw new TypeError("Expected a disposable object.")
  let dispose = asynchronous ? value[Symbol.asyncDispose] : undefined
  const fallback = dispose === null || dispose === undefined
  if (fallback) dispose = value[Symbol.dispose]
  if (typeof dispose !== "function") throw new TypeError("Expected a disposal method.")
  $ArraySet(stack, stack.length, [value, dispose, asynchronous, fallback])
  return value
}

function disposeResources(stack, completion, error) {
  let failed = false
  let pendingAwait = false
  let awaited = false
  function fail(next) {
    const message = next === error && next instanceof Error ? next.message : "An error was suppressed during disposal."
    error = completion === 1 || failed
      ? new SuppressedError(next, error, message) : next
    failed = true
  }
  function drain() {
    while (stack.length) {
      const [receiver, dispose, asynchronous, fallback] = stack[stack.length - 1]
      if (!asynchronous && pendingAwait && !awaited) {
        pendingAwait = false
        return Promise.resolve().then(drain)
      }
      stack.length--
      if (dispose === undefined) {
        pendingAwait = true
        continue
      }
      try {
        const result = $Call(dispose, receiver)
        if (asynchronous) {
          awaited = true
          return Promise.resolve(fallback ? undefined : result).then(drain, next => { fail(next); return drain() })
        }
      } catch (next) {
        fail(next)
        if (asynchronous && fallback) {
          awaited = true
          return Promise.resolve().then(drain)
        }
      }
    }
    if (pendingAwait && !awaited) return failed ? Promise.reject(error) : Promise.resolve()
    if (failed) throw error
  }
  return drain()
}
`
