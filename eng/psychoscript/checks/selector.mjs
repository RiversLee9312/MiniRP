import { strict as assert } from "node:assert"
import { test } from "node:test"
import { run } from "../test-fixture.mjs"

test("Text, vectors and projection work without a Library adapter", () => {
    const state = run(`
        const shared = { body: "Ｆｏｒｍ test" }
        const collection = {
            similar: { document: shared, embedding: [2, 0] },
            absent: { document: shared },
            opposite: { document: { body: "Form Test" }, embedding: [-1, 0] }
        }
        const score = Selector.field("embedding").cosineSimilarity(new Float32Array([1, 0]))
        const chosen = Selector.where(Selector.value().matchesText("form test"))
            .orderBy(score, "desc").select(collection)
        const projected = await chosen.result({ key: Selector.key(), score })
        const literal = Selector.where(Selector.value().matchesText("QUOTED \\"value\\""))
        const phrase = await literal.select(["A quoted \\"value\\"."]).result()
        return [Object.keys(projected), projected.similar, projected.opposite, projected.absent, phrase]
    `).poll()
    assert.equal(state.error, undefined)
    assert.deepEqual(state.result, [
        ["similar", "opposite", "absent"],
        { key: "similar", score: 1 },
        { key: "opposite", score: -1 },
        { key: "absent", score: null },
        ['A quoted "value".']
    ])
})

test("Nested record templates agree with the seeded object model", () => {
    const state = run(`
        const context = Selector.itemTemplate([{actorId:"", afterRow:{owner:"", visible:false}}])
        const row = context.afterRow.itemTemplate()
        const explicit = Selector.field("afterRow").itemTemplate({owner:""})
        const selector = Selector.where(row.visible.eq(true))
            .where(row.owner.eq(context.actorId))
            .where(explicit.owner.eq(context.actorId))
        let seed = 515
        const records = []
        const expected = []
        for (let id = 0; id < 80; id++) {
            seed = (seed * 97 + 13) % 997
            const actorId = String(seed % 7)
            const visible = seed % 3 === 0 ? true : 1
            const owner = seed % 5 === 0 ? actorId : String(seed % 3)
            const afterRow = seed % 8 === 0 ? null : {owner, visible}
            const item = {id, actorId, afterRow}
            const allowed = afterRow !== null && owner === actorId && visible === true
            if (await selector.eligible(item) !== allowed) throw Error("Incorrect eligibility for row " + id)
            if (allowed) expected.push({id, owner})
            records.push(item)
        }
        const projected = await selector.select(records).result({id:Selector.field("id"), owner:row.owner})
        if (expected.length === 0) throw Error("No positive samples")
        return JSON.stringify(projected) === JSON.stringify(expected)
    `).poll()
    assert.equal(state.error, undefined)
    assert.equal(state.result, true)
})
