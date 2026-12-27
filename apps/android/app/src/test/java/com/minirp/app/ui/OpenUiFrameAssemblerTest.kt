package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class OpenUiFrameAssemblerTest {
    private fun rejected(result: OpenUiFrameResult): OpenUiFrameResult.Rejected {
        assertTrue("Expected rejection, got $result", result is OpenUiFrameResult.Rejected)
        return result as OpenUiFrameResult.Rejected
    }

    @Test
    fun reassemblesLongFramesLosslesslyAndInOrder() {
        val original = "{\"type\":\"preview_result\",\"document\":\"7\",\"previewInvocation\":\"inv\",\"result\":{" +
            "\"text\":\"" + "长状态".repeat(12_000) + "😀尾部\"}}"
        val assembler = OpenUiFrameAssembler()
        val chunks = mutableListOf<String>()
        var offset = 0
        while (offset < original.length) {
            var end = minOf(original.length, offset + 17_000)
            if (end < original.length && original[end - 1].isHighSurrogate()) end--
            chunks.add(original.substring(offset, end))
            offset = end
        }
        assertTrue(chunks.size > 2)
        for ((index, chunk) in chunks.withIndex()) {
            val frameChars = chunk.length + 180
            val result = assembler.accept("inv:1", index, chunks.size, chunk, frameChars)
            if (index == chunks.lastIndex) {
                assertTrue(result is OpenUiFrameResult.Complete)
                assertEquals(original, (result as OpenUiFrameResult.Complete).message)
            } else {
                assertEquals(OpenUiFrameResult.Pending, result)
            }
        }
        assertEquals("preview-frame-duplicate", rejected(assembler.accept("inv:1", 0, chunks.size, chunks[0], 100)).code)
    }

    @Test
    fun rejectsOversizedFramesAndInvalidCounts() {
        val assembler = OpenUiFrameAssembler()
        val oversized = rejected(assembler.accept("inv:1", 0, 2, "x", OpenUiWebMessageLimit + 1))
        assertEquals("preview-frame-limit", oversized.code)
        assertTrue(oversized.message.contains(OpenUiWebMessageLimit.toString()))
        assertEquals("preview-frame-invalid", rejected(assembler.accept("", 0, 1, "x", 100)).code)
        assertEquals("preview-frame-invalid", rejected(assembler.accept("inv:1", -1, 1, "x", 100)).code)
        assertEquals("preview-frame-invalid", rejected(assembler.accept("inv:1", 0, 0, "x", 100)).code)
        assertEquals("preview-frame-invalid", rejected(OpenUiFrameAssembler(maxFrames = 2).accept("inv:1", 0, 3, "x", 100)).code)
    }

    @Test
    fun rejectsOutOfOrderInterleavedAndMixedTotals() {
        val first = OpenUiFrameAssembler()
        assertEquals(OpenUiFrameResult.Pending, first.accept("stream", 0, 3, "a", 200))
        assertEquals("preview-frame-order", rejected(first.accept("stream", 2, 3, "c", 200)).code)
        val interleaved = OpenUiFrameAssembler()
        assertEquals(OpenUiFrameResult.Pending, interleaved.accept("stream", 0, 3, "a", 200))
        assertEquals("preview-frame-order", rejected(interleaved.accept("other", 1, 3, "b", 200)).code)
        val changedTotal = OpenUiFrameAssembler()
        assertEquals(OpenUiFrameResult.Pending, changedTotal.accept("stream", 0, 3, "a", 200))
        assertEquals("preview-frame-order", rejected(changedTotal.accept("stream", 1, 2, "b", 200)).code)
        val lateStart = OpenUiFrameAssembler()
        assertEquals("preview-frame-order", rejected(lateStart.accept("stream", 1, 2, "b", 200)).code)
    }

    @Test
    fun reportsTheReassemblyResourceLimitInsteadOfDroppingTheTail() {
        val assembler = OpenUiFrameAssembler(maxReassembledChars = 8)
        assertEquals(OpenUiFrameResult.Pending, assembler.accept("stream", 0, 2, "abcdef", 200))
        val error = rejected(assembler.accept("stream", 1, 2, "ghi", 200))
        assertEquals("preview-too-large", error.code)
        assertTrue(error.message.contains("8-character"))
    }

    @Test
    fun resetClosesAPartialStreamAndClearsTheCompletedIdentity() {
        val assembler = OpenUiFrameAssembler()
        assertEquals(OpenUiFrameResult.Pending, assembler.accept("stream", 0, 2, "a", 200))
        assembler.reset()
        assertEquals("preview-frame-order", rejected(assembler.accept("stream", 1, 2, "b", 200)).code)
        val complete = assembler.accept("next", 0, 1, "whole", 200)
        assertTrue(complete is OpenUiFrameResult.Complete)
        assertEquals("whole", (complete as OpenUiFrameResult.Complete).message)
        assertEquals("preview-frame-duplicate", rejected(assembler.accept("next", 0, 1, "whole", 200)).code)
        assembler.reset()
        assertTrue(assembler.accept("next", 0, 1, "whole", 200) is OpenUiFrameResult.Complete)
    }
}
