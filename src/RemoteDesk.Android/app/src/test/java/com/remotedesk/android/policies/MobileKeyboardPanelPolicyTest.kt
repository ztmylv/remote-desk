package com.remotedesk.android.policies

import com.remotedesk.android.streaming.StreamSessionManager
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class MobileKeyboardPanelPolicyTest {

    @Test
    fun tabAndSectionTitlesMatchChineseUiSpec() {
        assertEquals("常用组合", MobileKeyboardTab.COMBOS.title)
        assertEquals("功能键", MobileKeyboardTab.FUNCTION_KEYS.title)
        assertEquals(2, MobileKeyboardPanelPolicy.shortcutSections.size)
        assertEquals("编辑效率", MobileKeyboardPanelPolicy.shortcutSections[0].section.title)
        assertEquals("窗口与系统", MobileKeyboardPanelPolicy.shortcutSections[1].section.title)
    }

    @Test
    fun nativeProtocolConstantsMirrorStreamSessionManager() {
        assertEquals(StreamSessionManager.KEY_DOWN, MobileKeyboardPanelPolicy.KEY_ACTION_DOWN)
        assertEquals(StreamSessionManager.KEY_UP, MobileKeyboardPanelPolicy.KEY_ACTION_UP)
        assertEquals(StreamSessionManager.HOTKEY_CTRL_ALT_DEL, MobileKeyboardPanelPolicy.NATIVE_HOTKEY_CTRL_ALT_DEL)
        assertEquals(StreamSessionManager.HOTKEY_WIN, MobileKeyboardPanelPolicy.NATIVE_HOTKEY_WIN)
        assertEquals(StreamSessionManager.HOTKEY_WIN_D, MobileKeyboardPanelPolicy.NATIVE_HOTKEY_WIN_D)
        assertEquals(StreamSessionManager.HOTKEY_ALT_TAB, MobileKeyboardPanelPolicy.NATIVE_HOTKEY_ALT_TAB)
        assertEquals(StreamSessionManager.HOTKEY_CTRL_SHIFT_ESC, MobileKeyboardPanelPolicy.NATIVE_HOTKEY_CTRL_SHIFT_ESC)
        assertEquals(StreamSessionManager.HOTKEY_WIN_L, MobileKeyboardPanelPolicy.NATIVE_HOTKEY_WIN_L)
    }

    @Test
    fun editingCombosCatalogIsCompleteAndAccurate() {
        val editing = MobileKeyboardPanelPolicy.editingCombos
        assertEquals(12, editing.size)

        val expected = listOf(
            Triple("复制", "Ctrl+C", 0x43),
            Triple("粘贴", "Ctrl+V", 0x56),
            Triple("剪切", "Ctrl+X", 0x58),
            Triple("全选", "Ctrl+A", 0x41),
            Triple("撤销", "Ctrl+Z", 0x5A),
            Triple("重做", "Ctrl+Y", 0x59),
            Triple("保存", "Ctrl+S", 0x53),
            Triple("查找", "Ctrl+F", 0x46),
            Triple("新建标签", "Ctrl+T", 0x54),
            Triple("关闭标签", "Ctrl+W", 0x57),
            Triple("恢复标签", "Ctrl+Shift+T", 0x54),
            Triple("切换输入法", "Win+Space", 0x20),
        )
        for ((index, spec) in expected.withIndex()) {
            val item = editing[index]
            assertEquals(spec.first, item.label)
            assertEquals(spec.second, item.keycapSubtitle)
            assertEquals(spec.third, item.vkCode)
            assertFalse(item.isExtended)
            assertNull(item.nativeHotkeyId)
            assertEquals(MobileShortcutSection.EDITING, item.section)
        }

        val reopenTab = editing.first { it.keycapSubtitle == "Ctrl+Shift+T" }
        assertEquals(KeyComboModifiers(ctrl = true, shift = true), reopenTab.modifiers)

        val switchIme = editing.first { it.keycapSubtitle == "Win+Space" }
        assertEquals(KeyComboModifiers(win = true), switchIme.modifiers)
    }

    @Test
    fun windowSystemCombosPreserveNativeHotkeyDispatchForSystemReservedKeys() {
        val sys = MobileKeyboardPanelPolicy.windowSystemCombos
        assertEquals(10, sys.size)

        val bySubtitle = sys.associateBy { it.keycapSubtitle }
        assertEquals(setOf(
            "Alt+Tab",
            "Alt+F4",
            "Win+D",
            "Win+Tab",
            "Win+E",
            "Win+R",
            "Win+Shift+S",
            "Ctrl+Shift+Esc",
            "Win+L",
            "Ctrl+Alt+Del",
        ), bySubtitle.keys)

        // Exactly the 5 system-reserved hotkeys map to native StreamSessionManager.HOTKEY_* IDs.
        assertEquals(StreamSessionManager.HOTKEY_ALT_TAB, bySubtitle["Alt+Tab"]!!.nativeHotkeyId)
        assertEquals(StreamSessionManager.HOTKEY_WIN_D, bySubtitle["Win+D"]!!.nativeHotkeyId)
        assertEquals(StreamSessionManager.HOTKEY_CTRL_SHIFT_ESC, bySubtitle["Ctrl+Shift+Esc"]!!.nativeHotkeyId)
        assertEquals(StreamSessionManager.HOTKEY_WIN_L, bySubtitle["Win+L"]!!.nativeHotkeyId)
        assertEquals(StreamSessionManager.HOTKEY_CTRL_ALT_DEL, bySubtitle["Ctrl+Alt+Del"]!!.nativeHotkeyId)

        val nativeCount = MobileKeyboardPanelPolicy.allCombos.count { it.nativeHotkeyId != null }
        assertEquals(5, nativeCount)

        // Verify non-native window/system combos carry accurate VK codes & modifiers.
        assertEquals(0x73, bySubtitle["Alt+F4"]!!.vkCode)
        assertEquals(KeyComboModifiers(alt = true), bySubtitle["Alt+F4"]!!.modifiers)
        assertNull(bySubtitle["Alt+F4"]!!.nativeHotkeyId)

        assertEquals(0x09, bySubtitle["Win+Tab"]!!.vkCode)
        assertEquals(KeyComboModifiers(win = true), bySubtitle["Win+Tab"]!!.modifiers)

        assertEquals(0x45, bySubtitle["Win+E"]!!.vkCode)
        assertEquals(0x52, bySubtitle["Win+R"]!!.vkCode)
        assertEquals(0x53, bySubtitle["Win+Shift+S"]!!.vkCode)
        assertEquals(KeyComboModifiers(win = true, shift = true), bySubtitle["Win+Shift+S"]!!.modifiers)

        // Ctrl+Alt+Del uses extended Delete VK 0x2E.
        assertEquals(0x2E, bySubtitle["Ctrl+Alt+Del"]!!.vkCode)
        assertTrue(bySubtitle["Ctrl+Alt+Del"]!!.isExtended)
    }

    @Test
    fun functionPadCatalogHasAccurateVkCodesAndExtendedFlags() {
        val sysNav = MobileKeyboardPanelPolicy.systemAndNavigationKeys
        assertEquals(14, sysNav.size)
        val byLabel = sysNav.associateBy { it.label }

        val expectedNonExtended = mapOf(
            "Esc" to 0x1B,
            "Tab" to 0x09,
            "Caps" to 0x14,
            "空格" to 0x20,
            "退格" to 0x08,
            "回车" to 0x0D,
        )
        for ((label, vk) in expectedNonExtended) {
            val key = byLabel[label]
            assertNotNull("Missing non-extended key $label", key)
            assertEquals(vk, key!!.vkCode)
            assertFalse("Expected isExtended=false for $label", key.isExtended)
        }

        val expectedExtended = mapOf(
            "Ins" to 0x2D,
            "Del" to 0x2E,
            "PrtSc" to 0x2C,
            "Home" to 0x24,
            "End" to 0x23,
            "PgUp" to 0x21,
            "PgDn" to 0x22,
            "Menu" to 0x5D,
        )
        for ((label, vk) in expectedExtended) {
            val key = byLabel[label]
            assertNotNull("Missing extended key $label", key)
            assertEquals(vk, key!!.vkCode)
            assertTrue("Expected isExtended=true for $label", key.isExtended)
        }

        // Dedicated D-pad arrows (all extended)
        assertEquals(4, MobileKeyboardPanelPolicy.arrowKeys.size)
        assertEquals(0x26, MobileKeyboardPanelPolicy.arrowUp.vkCode)
        assertEquals(0x28, MobileKeyboardPanelPolicy.arrowDown.vkCode)
        assertEquals(0x25, MobileKeyboardPanelPolicy.arrowLeft.vkCode)
        assertEquals(0x27, MobileKeyboardPanelPolicy.arrowRight.vkCode)
        for (arrow in MobileKeyboardPanelPolicy.arrowKeys) {
            assertTrue("Arrow ${arrow.label} must be extended", arrow.isExtended)
        }

        // Complete F1-F12
        val fKeys = MobileKeyboardPanelPolicy.functionKeysF1ToF12
        assertEquals(12, fKeys.size)
        for (i in 1..12) {
            val fKey = fKeys[i - 1]
            assertEquals("F$i", fKey.label)
            assertEquals(0x70 + i - 1, fKey.vkCode)
            assertFalse(fKey.isExtended)
        }

        // All descriptor IDs across both tabs must be unique.
        val allDescriptors = MobileKeyboardPanelPolicy.allCombos + MobileKeyboardPanelPolicy.allFunctionPadKeys
        assertEquals(allDescriptors.size, allDescriptors.map { it.id }.toSet().size)
    }

    @Test
    fun buildKeyComboStepsGeneratesBalancedSingleAndMultiModifierSequences() {
        // 1. Plain non-extended key (Esc)
        val escSteps = MobileKeyboardPanelPolicy.buildKeyComboSteps(
            vkCode = MobileKeyboardPanelPolicy.VK_ESCAPE,
            isExtended = false,
            modifiers = KeyComboModifiers.None,
        )
        assertEquals(2, escSteps.size)
        assertEquals(0x801B.toShort(), escSteps[0].moonlightKeyCode)
        assertTrue(escSteps[0].isDown)
        assertEquals(0.toByte(), escSteps[0].modifiers)
        assertEquals(0x801B.toShort(), escSteps[1].moonlightKeyCode)
        assertTrue(escSteps[1].isUp)
        assertEquals(0.toByte(), escSteps[1].modifiers)

        // 2. Single extended key (Arrow Up)
        val upSteps = MobileKeyboardPanelPolicy.buildKeyComboSteps(MobileKeyboardPanelPolicy.arrowUp)
        assertEquals(2, upSteps.size)
        assertEquals(0x8026.toShort(), upSteps[0].moonlightKeyCode)
        assertEquals(SessionInputPolicy.MOD_MASK_EXTENDED.toByte(), upSteps[0].modifiers)
        assertEquals(SessionInputPolicy.MOD_MASK_EXTENDED.toByte(), upSteps[1].modifiers)

        // 3. Ctrl+C
        val copy = MobileKeyboardPanelPolicy.editingCombos.first { it.keycapSubtitle == "Ctrl+C" }
        val copySteps = MobileKeyboardPanelPolicy.buildKeyComboSteps(copy)
        assertEquals(4, copySteps.size)
        assertEquals(SessionInputPolicy.VK_LCONTROL, copySteps[0].vkCode)
        assertTrue(copySteps[0].isDown)
        assertEquals(SessionInputPolicy.MOD_MASK_CTRL.toByte(), copySteps[0].modifiers)

        assertEquals(0x43, copySteps[1].vkCode)
        assertEquals(0x8043.toShort(), copySteps[1].moonlightKeyCode)
        assertTrue(copySteps[1].isDown)
        assertEquals(SessionInputPolicy.MOD_MASK_CTRL.toByte(), copySteps[1].modifiers)

        assertEquals(0x43, copySteps[2].vkCode)
        assertTrue(copySteps[2].isUp)
        assertEquals(SessionInputPolicy.MOD_MASK_CTRL.toByte(), copySteps[2].modifiers)

        assertEquals(SessionInputPolicy.VK_LCONTROL, copySteps[3].vkCode)
        assertTrue(copySteps[3].isUp)
        assertEquals(0.toByte(), copySteps[3].modifiers)

        // 4. Win+Shift+S -> Shift DOWN -> Win DOWN (with EXTENDED) -> S DOWN/UP -> Win UP -> Shift UP
        val snip = MobileKeyboardPanelPolicy.windowSystemCombos.first { it.keycapSubtitle == "Win+Shift+S" }
        val snipSteps = MobileKeyboardPanelPolicy.buildKeyComboSteps(snip)
        assertEquals(6, snipSteps.size)
        assertEquals(SessionInputPolicy.VK_LSHIFT, snipSteps[0].vkCode)
        assertTrue(snipSteps[0].isDown)
        assertEquals(SessionInputPolicy.MOD_MASK_SHIFT.toByte(), snipSteps[0].modifiers)

        assertEquals(SessionInputPolicy.VK_LWIN, snipSteps[1].vkCode)
        assertTrue(snipSteps[1].isDown)
        assertTrue(snipSteps[1].isExtended)
        assertEquals(
            (SessionInputPolicy.MOD_MASK_SHIFT or SessionInputPolicy.MOD_MASK_META or SessionInputPolicy.MOD_MASK_EXTENDED).toByte(),
            snipSteps[1].modifiers,
        )

        assertEquals(0x53, snipSteps[2].vkCode)
        assertTrue(snipSteps[2].isDown)
        assertEquals(
            (SessionInputPolicy.MOD_MASK_SHIFT or SessionInputPolicy.MOD_MASK_META).toByte(),
            snipSteps[2].modifiers,
        )

        assertEquals(0x53, snipSteps[3].vkCode)
        assertTrue(snipSteps[3].isUp)
        assertEquals(snipSteps[2].modifiers, snipSteps[3].modifiers)

        assertEquals(SessionInputPolicy.VK_LWIN, snipSteps[4].vkCode)
        assertTrue(snipSteps[4].isUp)
        assertEquals(SessionInputPolicy.MOD_MASK_SHIFT.toByte(), snipSteps[4].modifiers)

        assertEquals(SessionInputPolicy.VK_LSHIFT, snipSteps[5].vkCode)
        assertTrue(snipSteps[5].isUp)
        assertEquals(0.toByte(), snipSteps[5].modifiers)
    }

    @Test
    fun allCatalogItemsProduceBalancedLifoKeySequencesWithNoStuckModifiers() {
        val allItems = MobileKeyboardPanelPolicy.allCombos + MobileKeyboardPanelPolicy.allFunctionPadKeys
        for (item in allItems) {
            val steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(item)
            assertTrue("Expected even step count for ${item.id}", steps.size % 2 == 0)
            assertTrue("Expected at least 2 steps for ${item.id}", steps.size >= 2)

            val stack = ArrayDeque<Int>()
            for (step in steps) {
                assertEquals(
                    SessionInputPolicy.toMoonlightKeyCode(step.vkCode),
                    step.moonlightKeyCode,
                )
                if (step.isDown) {
                    stack.addLast(step.vkCode)
                } else {
                    assertTrue("Unexpected KEY_UP without matching DOWN for ${item.id}", stack.isNotEmpty())
                    assertEquals("LIFO release order violated for ${item.id}", stack.removeLast(), step.vkCode)
                }
            }
            assertTrue("Dangling pressed keys for ${item.id}", stack.isEmpty())
            if (item.modifiers.hasAny) {
                assertEquals("Final modifier release must clear mask for ${item.id}", 0.toByte(), steps.last().modifiers)
            }
        }
    }

    @Test
    fun extraStickyModifiersMergeWithFunctionKeysAndAvoidDuplicateModifierVk() {
        val shiftArrowSteps = MobileKeyboardPanelPolicy.buildKeyComboSteps(
            descriptor = MobileKeyboardPanelPolicy.arrowRight,
            extraModifiers = KeyComboModifiers(shift = true),
        )
        assertEquals(4, shiftArrowSteps.size)
        assertEquals(SessionInputPolicy.VK_LSHIFT, shiftArrowSteps[0].vkCode)
        assertEquals(MobileKeyboardPanelPolicy.VK_RIGHT, shiftArrowSteps[1].vkCode)
        assertEquals(
            (SessionInputPolicy.MOD_MASK_SHIFT or SessionInputPolicy.MOD_MASK_EXTENDED).toByte(),
            shiftArrowSteps[1].modifiers,
        )
        assertEquals(SessionInputPolicy.VK_LSHIFT, shiftArrowSteps[3].vkCode)
        assertEquals(0.toByte(), shiftArrowSteps[3].modifiers)

        // Target key matching modifier VK should not double-press the same modifier key.
        val dedupWinSteps = MobileKeyboardPanelPolicy.buildKeyComboSteps(
            vkCode = SessionInputPolicy.VK_LWIN,
            isExtended = true,
            modifiers = KeyComboModifiers(win = true),
        )
        assertEquals(2, dedupWinSteps.size)
        assertEquals(SessionInputPolicy.VK_LWIN, dedupWinSteps[0].vkCode)
        assertEquals(SessionInputPolicy.VK_LWIN, dedupWinSteps[1].vkCode)
    }

    @Test
    fun responsiveGridColumnsAndStickyResetHelpersWork() {
        assertEquals(4, MobileKeyboardPanelPolicy.comboColumns(isLandscape = true))
        assertEquals(3, MobileKeyboardPanelPolicy.comboColumns(isLandscape = false))
        assertEquals(6, MobileKeyboardPanelPolicy.functionKeyColumns(isLandscape = true))
        assertEquals(4, MobileKeyboardPanelPolicy.functionKeyColumns(isLandscape = false))

        val sticky = AndroidStickyModifiers(ctrl = true, alt = false, shift = true, win = true)
        assertEquals(
            KeyComboModifiers(ctrl = true, alt = false, shift = true, win = true),
            sticky.toComboModifiers(),
        )
        val cleared = AndroidKeyMapper.resetStickyModifiers(sticky)
        assertFalse(sticky.hasAny)
        assertFalse(cleared.hasAny)
        assertEquals(KeyComboModifiers.None, cleared.toComboModifiers())
    }
}
