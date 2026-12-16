package com.minirp.app.ui

import org.intellij.markdown.flavours.gfm.GFMElementTypes
import org.intellij.markdown.parser.MarkdownParser
import org.junit.Assert.*
import org.junit.Test

class ChatMathFlavourTest {
    @Test fun texMasksOnlyTheCurrentInlineRangeAndRetainsSourceOffsets() {
        val start = 100_000
        val span = "sample \\(α + β\\) end"
        val end = start + span.length
        val source = object : CharSequence {
            override val length = 1_000_000
            override fun get(index: Int): Char = span[index - start]
            override fun subSequence(startIndex: Int, endIndex: Int) =
                span.subSequence(startIndex - start, endIndex - start)
        }
        val lexer = ChatMathFlavour.createInlinesLexer()
        lexer.start(source, start, end, 0)
        val tokens = mutableListOf<String>()
        while (lexer.type != null) {
            tokens += source.subSequence(lexer.tokenStart, lexer.tokenEnd).toString()
            lexer.advance()
        }
        assertEquals(span, tokens.joinToString(""))
        assertTrue("\\(" in tokens && "\\)" in tokens)
        lexer.start("next", 0, 4, 0)
        assertEquals(0, lexer.tokenStart)
        assertEquals(4, lexer.tokenEnd)
    }

    @Test fun alternatingPlainAndTexParagraphsKeepAbsoluteFormulaRanges() {
        val source = (0..99).joinToString("\n\n") { "intro\n\n*line* \\(formula$it\\)" }
        val root = MarkdownParser(ChatMathFlavour).buildMarkdownTreeFromString(source)
        val formulas = root.children.flatMap { it.children }.filter { it.type == GFMElementTypes.INLINE_MATH }
        assertEquals((0..99).map { "\\(formula$it\\)" }, formulas.map { source.substring(it.startOffset, it.endOffset) })
    }
}
