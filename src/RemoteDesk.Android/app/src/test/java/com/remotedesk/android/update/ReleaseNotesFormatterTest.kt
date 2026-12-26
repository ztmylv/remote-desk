package com.remotedesk.android.update

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ReleaseNotesFormatterTest {
    @Test
    fun parsesStructuredMarkdownBlocksWithoutRawSyntax() {
        val raw = """
            <!-- auto generated -->
            ## 主要更新
            - **五端统一更新弹窗**：后台仅检测，绝不静默下载。
            - 优化 `StreamCore` 解码队列，降低弱网延迟。
              - 支持嵌套子项说明。
            1. 第一步校验 SHA-256
            2. 第二步拉起系统安装确认

            > [!WARNING]
            > 首次升级前请允许未知来源安装权限。

            ---

            查看 [完整更新说明](https://github.com/ztmylv/remote-desk/releases/tag/v2.3.0) 了解更多。
        """.trimIndent()

        val parsed = ReleaseNotesFormatter.parse(raw)
        assertFalse(parsed.isTruncated)
        assertEquals(4, parsed.blocks.size)

        val heading = parsed.blocks[0] as ReleaseNoteBlock.Heading
        assertEquals(2, heading.level)
        assertEquals("主要更新", heading.plainText)

        val list = parsed.blocks[1] as ReleaseNoteBlock.BulletList
        assertEquals(5, list.items.size)
        assertNull(list.items[0].marker)
        assertTrue(list.items[0].spans.any { it == ReleaseNoteSpan.Bold("五端统一更新弹窗") })
        assertTrue(list.items[1].spans.any { it == ReleaseNoteSpan.Code("StreamCore") })
        assertEquals(1, list.items[2].indentLevel)
        assertEquals("1.", list.items[3].marker)
        assertEquals("2.", list.items[4].marker)

        val callout = parsed.blocks[2] as ReleaseNoteBlock.Callout
        assertEquals(ReleaseNoteCalloutTone.WARNING, callout.tone)
        assertEquals("注意", callout.title)
        assertEquals("首次升级前请允许未知来源安装权限。", callout.plainText)

        val paragraph = parsed.blocks[3] as ReleaseNoteBlock.Paragraph
        assertTrue(
            paragraph.spans.any {
                it == ReleaseNoteSpan.Link(
                    label = "完整更新说明",
                    url = "https://github.com/ztmylv/remote-desk/releases/tag/v2.3.0",
                )
            },
        )

        val stripped = ReleaseNotesFormatter.stripMarkdown(raw)
        assertFalse(stripped.contains("##"))
        assertFalse(stripped.contains("**"))
        assertFalse(stripped.contains("[!WARNING]"))
        assertFalse(stripped.contains("<!--"))
    }

    @Test
    fun supportsAllGitHubAlertTonesAndPlainBlockquotes() {
        val raw = """
            > [!TIP]
            > 推荐使用 `Wi-Fi` 下载完整安装包。

            > [!IMPORTANT] 重要兼容提醒
            > 保留本地配置与配对证书。

            > 普通引用提示内容。
        """.trimIndent()

        val parsed = ReleaseNotesFormatter.parse(raw)
        assertEquals(3, parsed.blocks.size)

        val tip = parsed.blocks[0] as ReleaseNoteBlock.Callout
        assertEquals(ReleaseNoteCalloutTone.TIP, tip.tone)
        assertEquals("提示", tip.title)
        assertEquals("推荐使用 Wi-Fi 下载完整安装包。", tip.plainText)

        val important = parsed.blocks[1] as ReleaseNoteBlock.Callout
        assertEquals(ReleaseNoteCalloutTone.IMPORTANT, important.tone)
        assertEquals("重要", important.title)
        assertTrue(important.plainText.contains("重要兼容提醒"))
        assertTrue(important.plainText.contains("保留本地配置与配对证书。"))

        val plainQuote = parsed.blocks[2] as ReleaseNoteBlock.Callout
        assertEquals(ReleaseNoteCalloutTone.NOTE, plainQuote.tone)
        assertNull(plainQuote.title)
        assertEquals("普通引用提示内容。", plainQuote.plainText)
    }

    @Test
    fun parsesCodeBlocksChecklistsAndSanitizesUnsafeLinks() {
        val raw = """
            - [x] 支持 Android 端更新红点
            - [ ] 保持 snake_case_flag 不被拆断
            - 忽略 [危险链接](javascript:alert(1)) 与 ~~旧提示~~ 以及 *斜体说明*

            ```sh
            adb install RemoteDesk.apk
            ```
        """.trimIndent()

        val parsed = ReleaseNotesFormatter.parse(raw)
        assertEquals(2, parsed.blocks.size)

        val list = parsed.blocks[0] as ReleaseNoteBlock.BulletList
        assertEquals("✓ 支持 Android 端更新红点", list.items[0].plainText)
        assertEquals("○ 保持 snake_case_flag 不被拆断", list.items[1].plainText)
        assertEquals("忽略 危险链接 与 旧提示 以及 斜体说明", list.items[2].plainText)
        assertFalse(list.items[2].spans.any { it is ReleaseNoteSpan.Link })

        val code = parsed.blocks[1] as ReleaseNoteBlock.CodeBlock
        assertEquals("sh", code.language)
        assertEquals("adb install RemoteDesk.apk", code.code)
    }

    @Test
    fun handlesEmptyBlankAndTruncatedBodyGracefully() {
        val empty = ReleaseNotesFormatter.parse("   \n\r\n   ")
        assertTrue(empty.blocks.isEmpty())
        assertFalse(empty.isTruncated)

        val manyHeadings = (1..10).joinToString("\n\n") { "### 小节 $it" }
        val truncated = ReleaseNotesFormatter.parse(manyHeadings, maxBlocks = 4)
        assertEquals(4, truncated.blocks.size)
        assertTrue(truncated.isTruncated)
    }

    @Test
    fun preservesMathAsterisksEscapesAndBalancedParenLinks() {
        val spans = ReleaseNotesFormatter.parseInlineSpans(
            """分辨率 1920 * 1080 与 \*字面星号\*，参考 [文档](https://example.com/path_(v2))""",
        )
        assertEquals(2, spans.size)
        assertEquals(ReleaseNoteSpan.Text("分辨率 1920 * 1080 与 *字面星号*，参考 "), spans[0])
        assertEquals(ReleaseNoteSpan.Link("文档", "https://example.com/path_(v2)"), spans[1])
    }
}
