package com.remotedesk.android.update

internal enum class ReleaseNoteCalloutTone(val defaultTitle: String) {
    NOTE("说明"),
    TIP("提示"),
    IMPORTANT("重要"),
    WARNING("注意"),
    CAUTION("警告"),
}

internal sealed interface ReleaseNoteSpan {
    val plainText: String

    data class Text(val value: String) : ReleaseNoteSpan {
        override val plainText: String get() = value
    }

    data class Bold(val value: String) : ReleaseNoteSpan {
        override val plainText: String get() = value
    }

    data class Code(val value: String) : ReleaseNoteSpan {
        override val plainText: String get() = value
    }

    data class Link(val label: String, val url: String?) : ReleaseNoteSpan {
        override val plainText: String get() = label
    }
}

internal data class ReleaseNoteBulletItem(
    val marker: String?,
    val spans: List<ReleaseNoteSpan>,
    val indentLevel: Int = 0,
) {
    val plainText: String
        get() = spans.joinToString(separator = "") { it.plainText }
}

internal sealed interface ReleaseNoteBlock {
    data class Heading(
        val level: Int,
        val spans: List<ReleaseNoteSpan>,
    ) : ReleaseNoteBlock {
        val plainText: String
            get() = spans.joinToString(separator = "") { it.plainText }
    }

    data class BulletList(
        val items: List<ReleaseNoteBulletItem>,
    ) : ReleaseNoteBlock

    data class Callout(
        val tone: ReleaseNoteCalloutTone,
        val title: String?,
        val paragraphs: List<List<ReleaseNoteSpan>>,
    ) : ReleaseNoteBlock {
        val plainText: String
            get() = paragraphs.joinToString(separator = "\n") { line ->
                line.joinToString(separator = "") { it.plainText }
            }
    }

    data class Paragraph(
        val spans: List<ReleaseNoteSpan>,
    ) : ReleaseNoteBlock {
        val plainText: String
            get() = spans.joinToString(separator = "") { it.plainText }
    }

    data class CodeBlock(
        val language: String?,
        val code: String,
    ) : ReleaseNoteBlock
}

internal data class FormattedReleaseNotes(
    val blocks: List<ReleaseNoteBlock>,
    val isTruncated: Boolean = false,
)

internal object ReleaseNotesFormatter {
    private const val DEFAULT_MAX_BLOCKS = 60

    private val htmlCommentRegex = Regex("<!--[\\s\\S]*?-->")
    private val brTagRegex = Regex("<br\\s*/?>", RegexOption.IGNORE_CASE)
    private val summaryTagRegex = Regex("<summary>(.*?)</summary>", setOf(RegexOption.IGNORE_CASE, RegexOption.DOT_MATCHES_ALL))
    private val detailsTagRegex = Regex("</?details[^>]*>", RegexOption.IGNORE_CASE)
    private val horizontalRuleRegex = Regex("^\\s{0,3}([-*_])(?:\\s*\\1){2,}\\s*$")
    private val fenceRegex = Regex("^\\s{0,3}(`{3,}|~{3,})\\s*([A-Za-z0-9_+.-]*)?\\s*$")
    private val headingRegex = Regex("^\\s{0,3}(#{1,6})\\s+(.+?)\\s*#*\\s*$")
    private val blockquoteRegex = Regex("^\\s{0,3}>\\s?(.*)$")
    private val alertDirectiveRegex = Regex("^\\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\\]\\s*(.*)$", RegexOption.IGNORE_CASE)
    private val unorderedListRegex = Regex("^([ \\t]*)([-*+])\\s+(.+)$")
    private val orderedListRegex = Regex("^([ \\t]*)(\\d{1,3})[.)]\\s+(.+)$")
    private val checkboxCheckedRegex = Regex("^\\[[xX]\\]\\s+(.+)$")
    private val checkboxUncheckedRegex = Regex("^\\[ \\]\\s+(.+)$")

    fun parse(raw: String, maxBlocks: Int = DEFAULT_MAX_BLOCKS): FormattedReleaseNotes {
        val normalized = preprocessRaw(raw)
        if (normalized.isBlank()) {
            return FormattedReleaseNotes(emptyList(), isTruncated = false)
        }

        val lines = normalized.split('\n')
        val blocks = mutableListOf<ReleaseNoteBlock>()
        var truncated = false
        var i = 0

        fun addBlock(block: ReleaseNoteBlock): Boolean {
            if (blocks.size >= maxBlocks) {
                truncated = true
                return false
            }
            blocks += block
            return true
        }

        while (i < lines.size) {
            val line = lines[i]
            val trimmed = line.trim()

            if (trimmed.isEmpty() || horizontalRuleRegex.matches(line)) {
                i++
                continue
            }

            // Fenced code block
            val fenceMatch = fenceRegex.matchEntire(line)
            if (fenceMatch != null) {
                val fenceChars = fenceMatch.groupValues[1]
                val fenceChar = fenceChars.first()
                val fenceLen = fenceChars.length
                val language = fenceMatch.groupValues[2].trim().ifEmpty { null }
                i++
                val codeLines = mutableListOf<String>()
                while (i < lines.size) {
                    val closingTrimmed = lines[i].trim()
                    if (closingTrimmed.length >= fenceLen &&
                        closingTrimmed.all { it == fenceChar }
                    ) {
                        i++
                        break
                    }
                    codeLines += lines[i]
                    i++
                }
                val code = codeLines.joinToString("\n").trimEnd()
                if (code.isNotBlank() && !addBlock(ReleaseNoteBlock.CodeBlock(language, code))) {
                    break
                }
                continue
            }

            // Heading
            val headingMatch = headingRegex.matchEntire(line)
            if (headingMatch != null) {
                val level = headingMatch.groupValues[1].length.coerceIn(1, 3)
                val spans = parseInlineSpans(headingMatch.groupValues[2].trim())
                i++
                if (spans.isNotEmpty() && !addBlock(ReleaseNoteBlock.Heading(level, spans))) {
                    break
                }
                continue
            }

            // Blockquote / GitHub Alert callout
            if (blockquoteRegex.matches(line)) {
                val quoteLines = mutableListOf<String>()
                while (i < lines.size) {
                    val qm = blockquoteRegex.matchEntire(lines[i]) ?: break
                    quoteLines += qm.groupValues[1]
                    i++
                }
                val callout = parseCallout(quoteLines)
                if (callout != null && !addBlock(callout)) {
                    break
                }
                continue
            }

            // Unordered or ordered list
            if (unorderedListRegex.matches(line) || orderedListRegex.matches(line)) {
                val items = mutableListOf<ReleaseNoteBulletItem>()
                while (i < lines.size) {
                    val current = lines[i]
                    val uMatch = unorderedListRegex.matchEntire(current)
                    val oMatch = if (uMatch == null) orderedListRegex.matchEntire(current) else null
                    if (uMatch == null && oMatch == null) {
                        break
                    }
                    val indentRaw = if (uMatch != null) uMatch.groupValues[1] else oMatch!!.groupValues[1]
                    val marker = if (uMatch != null) null else "${oMatch!!.groupValues[2]}."
                    val rawItemText = if (uMatch != null) uMatch.groupValues[3] else oMatch!!.groupValues[3]
                    val indentLevel = computeIndentLevel(indentRaw)
                    i++

                    val itemLines = mutableListOf(normalizeChecklistPrefix(rawItemText.trim()))
                    while (i < lines.size) {
                        val next = lines[i]
                        if (next.isBlank() || isBlockStarter(next)) break
                        if (next.startsWith("  ") || next.startsWith("\t")) {
                            itemLines += next.trim()
                            i++
                        } else {
                            break
                        }
                    }

                    val combined = joinWrappedLines(itemLines)
                    val spans = parseInlineSpans(combined)
                    if (spans.isNotEmpty()) {
                        items += ReleaseNoteBulletItem(
                            marker = marker,
                            spans = spans,
                            indentLevel = indentLevel,
                        )
                    }
                }
                if (items.isNotEmpty() && !addBlock(ReleaseNoteBlock.BulletList(items))) {
                    break
                }
                continue
            }

            // Paragraph
            val paragraphLines = mutableListOf<String>()
            while (i < lines.size) {
                val current = lines[i]
                if (current.isBlank() || isBlockStarter(current)) break
                paragraphLines += current.trim()
                i++
            }
            val combined = joinWrappedLines(paragraphLines)
            val spans = parseInlineSpans(combined)
            if (spans.isNotEmpty() && !addBlock(ReleaseNoteBlock.Paragraph(spans))) {
                break
            }
        }

        return FormattedReleaseNotes(blocks = blocks, isTruncated = truncated)
    }

    fun stripMarkdown(raw: String): String {
        val parsed = parse(raw)
        if (parsed.blocks.isEmpty()) return ""
        return parsed.blocks.joinToString("\n") { block ->
            when (block) {
                is ReleaseNoteBlock.Heading -> block.plainText
                is ReleaseNoteBlock.BulletList -> block.items.joinToString("\n") { item ->
                    val prefix = item.marker?.let { "$it " } ?: "• "
                    "  ".repeat(item.indentLevel) + prefix + item.plainText
                }
                is ReleaseNoteBlock.Callout -> {
                    val body = block.plainText
                    if (block.title != null) "${block.title}：$body" else body
                }
                is ReleaseNoteBlock.Paragraph -> block.plainText
                is ReleaseNoteBlock.CodeBlock -> block.code
            }
        }
    }

    fun sanitizeLinkUrl(rawUrl: String): String? {
        val trimmed = rawUrl.trim().removePrefix("<").removeSuffix(">").trim()
        if (trimmed.isEmpty() || trimmed.any { it.isWhitespace() || it.isISOControl() }) {
            return null
        }
        val lower = trimmed.lowercase()
        if (!lower.startsWith("https://") && !lower.startsWith("http://")) {
            return null
        }
        val afterScheme = trimmed.substringAfter("://")
        if (afterScheme.isEmpty() || afterScheme.startsWith("/") || afterScheme.startsWith(".")) {
            return null
        }
        return trimmed
    }

    fun parseInlineSpans(raw: String): List<ReleaseNoteSpan> {
        if (raw.isEmpty()) return emptyList()
        val spans = mutableListOf<ReleaseNoteSpan>()
        val textBuffer = StringBuilder()

        fun flushText() {
            if (textBuffer.isNotEmpty()) {
                val content = textBuffer.toString()
                textBuffer.setLength(0)
                val last = spans.lastOrNull()
                if (last is ReleaseNoteSpan.Text) {
                    spans[spans.lastIndex] = ReleaseNoteSpan.Text(last.value + content)
                } else {
                    spans += ReleaseNoteSpan.Text(content)
                }
            }
        }

        var i = 0
        val n = raw.length
        while (i < n) {
            val ch = raw[i]

            // Backslash escape for common Markdown punctuation.
            if (ch == '\\' && i + 1 < n && raw[i + 1] in "\\`*_~#[]()!>+-.") {
                textBuffer.append(raw[i + 1])
                i += 2
                continue
            }

            // Inline code: `code`
            if (ch == '`') {
                val end = raw.indexOf('`', i + 1)
                if (end > i + 1) {
                    val code = raw.substring(i + 1, end)
                    flushText()
                    spans += ReleaseNoteSpan.Code(code)
                    i = end + 1
                    continue
                }
            }

            // Image syntax: ![alt](url) -> render alt as plain text to avoid raw markup.
            if (ch == '!' && i + 1 < n && raw[i + 1] == '[') {
                val closeBracket = raw.indexOf(']', i + 2)
                if (closeBracket > i + 1 && closeBracket + 1 < n && raw[closeBracket + 1] == '(') {
                    val closeParen = findMatchingParen(raw, closeBracket + 1)
                    if (closeParen > closeBracket + 1) {
                        val alt = raw.substring(i + 2, closeBracket).trim()
                        if (alt.isNotEmpty()) {
                            textBuffer.append(alt)
                        }
                        i = closeParen + 1
                        continue
                    }
                }
            }

            // Link syntax: [label](url)
            if (ch == '[') {
                val closeBracket = raw.indexOf(']', i + 1)
                if (closeBracket > i && closeBracket + 1 < n && raw[closeBracket + 1] == '(') {
                    val closeParen = findMatchingParen(raw, closeBracket + 1)
                    if (closeParen > closeBracket + 1) {
                        val rawLabel = raw.substring(i + 1, closeBracket).trim()
                        val rawUrl = raw.substring(closeBracket + 2, closeParen).trim()
                        val safeUrl = sanitizeLinkUrl(rawUrl)
                        val cleanLabel = stripInlineMarkers(rawLabel).ifBlank { safeUrl ?: rawLabel }
                        if (cleanLabel.isNotEmpty()) {
                            if (safeUrl != null) {
                                flushText()
                                spans += ReleaseNoteSpan.Link(cleanLabel, safeUrl)
                            } else {
                                textBuffer.append(cleanLabel)
                            }
                        }
                        i = closeParen + 1
                        continue
                    }
                }
            }

            // Bold: **text**
            if (ch == '*' && i + 1 < n && raw[i + 1] == '*') {
                val end = raw.indexOf("**", i + 2)
                if (end > i + 2) {
                    val inner = stripInlineMarkers(raw.substring(i + 2, end))
                    if (inner.isNotEmpty()) {
                        flushText()
                        spans += ReleaseNoteSpan.Bold(inner)
                        i = end + 2
                        continue
                    }
                }
            }

            // Bold: __text__ (avoid breaking snake_case identifiers)
            if (ch == '_' && i + 1 < n && raw[i + 1] == '_' &&
                (i == 0 || !raw[i - 1].isLetterOrDigit())
            ) {
                val end = raw.indexOf("__", i + 2)
                if (end > i + 2 && (end + 2 >= n || !raw[end + 2].isLetterOrDigit())) {
                    val inner = stripInlineMarkers(raw.substring(i + 2, end))
                    if (inner.isNotEmpty()) {
                        flushText()
                        spans += ReleaseNoteSpan.Bold(inner)
                        i = end + 2
                        continue
                    }
                }
            }

            // Strikethrough: ~~text~~ -> keep clean text without raw tildes
            if (ch == '~' && i + 1 < n && raw[i + 1] == '~') {
                val end = raw.indexOf("~~", i + 2)
                if (end > i + 2) {
                    textBuffer.append(stripInlineMarkers(raw.substring(i + 2, end)))
                    i = end + 2
                    continue
                }
            }

            // Italic: *text* -> strip raw asterisks without disturbing math like "2 * 3"
            if (ch == '*' && (i + 1 < n && !raw[i + 1].isWhitespace() && raw[i + 1] != '*')) {
                val end = findClosingSingleAsterisk(raw, i + 1)
                if (end > i + 1) {
                    textBuffer.append(stripInlineMarkers(raw.substring(i + 1, end)))
                    i = end + 1
                    continue
                }
            }

            textBuffer.append(ch)
            i++
        }

        flushText()
        return spans
    }

    private fun preprocessRaw(raw: String): String {
        var text = raw.replace("\r\n", "\n").replace('\r', '\n')
        text = htmlCommentRegex.replace(text, "")
        text = brTagRegex.replace(text, "\n")
        text = summaryTagRegex.replace(text) { match ->
            val summary = match.groupValues[1].trim()
            if (summary.isEmpty()) "" else "\n### $summary\n"
        }
        text = detailsTagRegex.replace(text, "\n")
        return text.trim()
    }

    private fun parseCallout(quoteLines: List<String>): ReleaseNoteBlock.Callout? {
        if (quoteLines.isEmpty()) return null
        var tone = ReleaseNoteCalloutTone.NOTE
        var title: String? = null
        val contentLines = mutableListOf<String>()

        val firstTrimmed = quoteLines.first().trim()
        val alertMatch = alertDirectiveRegex.matchEntire(firstTrimmed)
        if (alertMatch != null) {
            tone = when (alertMatch.groupValues[1].uppercase()) {
                "TIP" -> ReleaseNoteCalloutTone.TIP
                "IMPORTANT" -> ReleaseNoteCalloutTone.IMPORTANT
                "WARNING" -> ReleaseNoteCalloutTone.WARNING
                "CAUTION" -> ReleaseNoteCalloutTone.CAUTION
                else -> ReleaseNoteCalloutTone.NOTE
            }
            title = tone.defaultTitle
            val trailing = alertMatch.groupValues[2].trim()
            if (trailing.isNotEmpty()) {
                contentLines += trailing
            }
            for (idx in 1 until quoteLines.size) {
                contentLines += quoteLines[idx]
            }
        } else {
            contentLines += quoteLines
        }

        val paragraphs = mutableListOf<List<ReleaseNoteSpan>>()
        val currentParagraph = mutableListOf<String>()

        fun flushParagraph() {
            if (currentParagraph.isNotEmpty()) {
                val spans = parseInlineSpans(joinWrappedLines(currentParagraph))
                if (spans.isNotEmpty()) {
                    paragraphs += spans
                }
                currentParagraph.clear()
            }
        }

        for (rawLine in contentLines) {
            val trimmed = rawLine.trim()
            if (trimmed.isEmpty()) {
                flushParagraph()
            } else {
                currentParagraph += trimmed
            }
        }
        flushParagraph()

        if (paragraphs.isEmpty() && title == null) return null
        return ReleaseNoteBlock.Callout(tone = tone, title = title, paragraphs = paragraphs)
    }

    private fun isBlockStarter(line: String): Boolean {
        return horizontalRuleRegex.matches(line) ||
            fenceRegex.matches(line) ||
            headingRegex.matches(line) ||
            blockquoteRegex.matches(line) ||
            unorderedListRegex.matches(line) ||
            orderedListRegex.matches(line)
    }

    private fun computeIndentLevel(indentRaw: String): Int {
        var spaces = 0
        for (ch in indentRaw) {
            spaces += if (ch == '\t') 2 else 1
        }
        return (spaces / 2).coerceIn(0, 2)
    }

    private fun normalizeChecklistPrefix(text: String): String {
        checkboxCheckedRegex.matchEntire(text)?.let { return "✓ ${it.groupValues[1]}" }
        checkboxUncheckedRegex.matchEntire(text)?.let { return "○ ${it.groupValues[1]}" }
        return text
    }

    private fun joinWrappedLines(lines: List<String>): String {
        if (lines.isEmpty()) return ""
        val sb = StringBuilder()
        for (line in lines) {
            val trimmed = line.trim()
            if (trimmed.isEmpty()) continue
            if (sb.isNotEmpty()) {
                val prevLast = sb[sb.length - 1]
                val nextFirst = trimmed[0]
                if (prevLast.code < 128 && nextFirst.code < 128) {
                    sb.append(' ')
                }
            }
            sb.append(trimmed)
        }
        return sb.toString()
    }

    private fun findClosingSingleAsterisk(raw: String, start: Int): Int {
        var j = start
        while (j < raw.length) {
            if (raw[j] == '\\') {
                j += 2
                continue
            }
            if (raw[j] == '*') {
                val prev = raw[j - 1]
                val nextIsStar = j + 1 < raw.length && raw[j + 1] == '*'
                if (!prev.isWhitespace() && !nextIsStar) {
                    return j
                }
            }
            j++
        }
        return -1
    }

    private fun findMatchingParen(raw: String, openParenIndex: Int): Int {
        var depth = 0
        var firstClose = -1
        var j = openParenIndex
        while (j < raw.length) {
            when (raw[j]) {
                '(' -> depth++
                ')' -> {
                    if (firstClose < 0) firstClose = j
                    depth--
                    if (depth == 0) return j
                }
                '\n' -> break
            }
            j++
        }
        return firstClose
    }

    private fun stripInlineMarkers(raw: String): String {
        return raw
            .replace("**", "")
            .replace("~~", "")
            .replace("`", "")
            .trim()
    }
}
