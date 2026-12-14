package com.remotedesk.android.policies

enum class MobileKeyboardTab(val title: String) {
    COMBOS("常用组合"),
    FUNCTION_KEYS("功能键"),
}

enum class MobileShortcutSection(val title: String) {
    EDITING("编辑效率"),
    WINDOW_SYSTEM("窗口与系统"),
}

data class KeyComboModifiers(
    val ctrl: Boolean = false,
    val alt: Boolean = false,
    val shift: Boolean = false,
    val win: Boolean = false,
) {
    val isEmpty: Boolean
        get() = !ctrl && !alt && !shift && !win

    val hasAny: Boolean
        get() = ctrl || alt || shift || win

    val moonlightModifierMask: Int
        get() {
            var mask = 0
            if (shift) mask = mask or SessionInputPolicy.MOD_MASK_SHIFT
            if (ctrl) mask = mask or SessionInputPolicy.MOD_MASK_CTRL
            if (alt) mask = mask or SessionInputPolicy.MOD_MASK_ALT
            if (win) mask = mask or SessionInputPolicy.MOD_MASK_META
            return mask
        }

    fun mergedWith(other: KeyComboModifiers): KeyComboModifiers = KeyComboModifiers(
        ctrl = ctrl || other.ctrl,
        alt = alt || other.alt,
        shift = shift || other.shift,
        win = win || other.win,
    )

    companion object {
        val None = KeyComboModifiers()
    }
}

data class MobileKeyDescriptor(
    val id: String,
    val label: String,
    val keycapSubtitle: String,
    val vkCode: Int,
    val isExtended: Boolean = false,
    val modifiers: KeyComboModifiers = KeyComboModifiers.None,
    val nativeHotkeyId: Int? = null,
    val section: MobileShortcutSection? = null,
) {
    val vkCodeShort: Short
        get() = vkCode.toShort()

    val moonlightKeyCode: Short
        get() = SessionInputPolicy.toMoonlightKeyCode(vkCode)
}

data class MobileShortcutSectionGroup(
    val section: MobileShortcutSection,
    val items: List<MobileKeyDescriptor>,
)

data class KeyEventStep(
    val vkCode: Int,
    val moonlightKeyCode: Short,
    val keyAction: Byte,
    val modifiers: Byte,
    val isExtended: Boolean = false,
) {
    val isDown: Boolean
        get() = keyAction == MobileKeyboardPanelPolicy.KEY_ACTION_DOWN

    val isUp: Boolean
        get() = keyAction == MobileKeyboardPanelPolicy.KEY_ACTION_UP
}

object MobileKeyboardPanelPolicy {
    // Mirrors StreamSessionManager.KEY_DOWN / KEY_UP without pulling Android dependencies.
    const val KEY_ACTION_DOWN: Byte = 0x03
    const val KEY_ACTION_UP: Byte = 0x04

    // Mirrors StreamSessionManager.HOTKEY_* IDs.
    const val NATIVE_HOTKEY_CTRL_ALT_DEL: Int = 1
    const val NATIVE_HOTKEY_WIN: Int = 2
    const val NATIVE_HOTKEY_WIN_D: Int = 3
    const val NATIVE_HOTKEY_ALT_TAB: Int = 4
    const val NATIVE_HOTKEY_CTRL_SHIFT_ESC: Int = 5
    const val NATIVE_HOTKEY_WIN_L: Int = 6

    // Windows virtual-key codes used by the mobile shortcut & function panel.
    const val VK_BACK: Int = 0x08
    const val VK_TAB: Int = 0x09
    const val VK_RETURN: Int = 0x0D
    const val VK_CAPITAL: Int = 0x14
    const val VK_ESCAPE: Int = 0x1B
    const val VK_SPACE: Int = 0x20
    const val VK_PRIOR: Int = 0x21
    const val VK_NEXT: Int = 0x22
    const val VK_END: Int = 0x23
    const val VK_HOME: Int = 0x24
    const val VK_LEFT: Int = 0x25
    const val VK_UP: Int = 0x26
    const val VK_RIGHT: Int = 0x27
    const val VK_DOWN: Int = 0x28
    const val VK_SNAPSHOT: Int = 0x2C
    const val VK_INSERT: Int = 0x2D
    const val VK_DELETE: Int = 0x2E
    const val VK_APPS: Int = 0x5D
    const val VK_F1: Int = 0x70
    const val VK_F4: Int = 0x73
    const val VK_F12: Int = 0x7B

    val editingCombos: List<MobileKeyDescriptor> = listOf(
        MobileKeyDescriptor(
            id = "combo_copy",
            label = "复制",
            keycapSubtitle = "Ctrl+C",
            vkCode = 0x43,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_paste",
            label = "粘贴",
            keycapSubtitle = "Ctrl+V",
            vkCode = 0x56,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_cut",
            label = "剪切",
            keycapSubtitle = "Ctrl+X",
            vkCode = 0x58,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_select_all",
            label = "全选",
            keycapSubtitle = "Ctrl+A",
            vkCode = 0x41,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_undo",
            label = "撤销",
            keycapSubtitle = "Ctrl+Z",
            vkCode = 0x5A,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_redo",
            label = "重做",
            keycapSubtitle = "Ctrl+Y",
            vkCode = 0x59,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_save",
            label = "保存",
            keycapSubtitle = "Ctrl+S",
            vkCode = 0x53,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_find",
            label = "查找",
            keycapSubtitle = "Ctrl+F",
            vkCode = 0x46,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_new_tab",
            label = "新建标签",
            keycapSubtitle = "Ctrl+T",
            vkCode = 0x54,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_close_tab",
            label = "关闭标签",
            keycapSubtitle = "Ctrl+W",
            vkCode = 0x57,
            modifiers = KeyComboModifiers(ctrl = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_reopen_tab",
            label = "恢复标签",
            keycapSubtitle = "Ctrl+Shift+T",
            vkCode = 0x54,
            modifiers = KeyComboModifiers(ctrl = true, shift = true),
            section = MobileShortcutSection.EDITING,
        ),
        MobileKeyDescriptor(
            id = "combo_switch_ime",
            label = "切换输入法",
            keycapSubtitle = "Win+Space",
            vkCode = VK_SPACE,
            modifiers = KeyComboModifiers(win = true),
            section = MobileShortcutSection.EDITING,
        ),
    )

    val windowSystemCombos: List<MobileKeyDescriptor> = listOf(
        MobileKeyDescriptor(
            id = "combo_alt_tab",
            label = "切换窗口",
            keycapSubtitle = "Alt+Tab",
            vkCode = VK_TAB,
            modifiers = KeyComboModifiers(alt = true),
            nativeHotkeyId = NATIVE_HOTKEY_ALT_TAB,
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_alt_f4",
            label = "关闭窗口",
            keycapSubtitle = "Alt+F4",
            vkCode = VK_F4,
            modifiers = KeyComboModifiers(alt = true),
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_win_d",
            label = "显示桌面",
            keycapSubtitle = "Win+D",
            vkCode = 0x44,
            modifiers = KeyComboModifiers(win = true),
            nativeHotkeyId = NATIVE_HOTKEY_WIN_D,
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_win_tab",
            label = "任务视图",
            keycapSubtitle = "Win+Tab",
            vkCode = VK_TAB,
            modifiers = KeyComboModifiers(win = true),
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_win_e",
            label = "资源管理器",
            keycapSubtitle = "Win+E",
            vkCode = 0x45,
            modifiers = KeyComboModifiers(win = true),
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_win_r",
            label = "运行",
            keycapSubtitle = "Win+R",
            vkCode = 0x52,
            modifiers = KeyComboModifiers(win = true),
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_win_shift_s",
            label = "区域截屏",
            keycapSubtitle = "Win+Shift+S",
            vkCode = 0x53,
            modifiers = KeyComboModifiers(win = true, shift = true),
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_ctrl_shift_esc",
            label = "任务管理器",
            keycapSubtitle = "Ctrl+Shift+Esc",
            vkCode = VK_ESCAPE,
            modifiers = KeyComboModifiers(ctrl = true, shift = true),
            nativeHotkeyId = NATIVE_HOTKEY_CTRL_SHIFT_ESC,
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_win_l",
            label = "锁屏",
            keycapSubtitle = "Win+L",
            vkCode = 0x4C,
            modifiers = KeyComboModifiers(win = true),
            nativeHotkeyId = NATIVE_HOTKEY_WIN_L,
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
        MobileKeyDescriptor(
            id = "combo_ctrl_alt_del",
            label = "安全选项",
            keycapSubtitle = "Ctrl+Alt+Del",
            vkCode = VK_DELETE,
            isExtended = true,
            modifiers = KeyComboModifiers(ctrl = true, alt = true),
            nativeHotkeyId = NATIVE_HOTKEY_CTRL_ALT_DEL,
            section = MobileShortcutSection.WINDOW_SYSTEM,
        ),
    )

    val shortcutSections: List<MobileShortcutSectionGroup> = listOf(
        MobileShortcutSectionGroup(MobileShortcutSection.EDITING, editingCombos),
        MobileShortcutSectionGroup(MobileShortcutSection.WINDOW_SYSTEM, windowSystemCombos),
    )

    val allCombos: List<MobileKeyDescriptor> = editingCombos + windowSystemCombos

    val primarySystemKeys: List<MobileKeyDescriptor> = listOf(
        MobileKeyDescriptor(id = "key_esc", label = "Esc", keycapSubtitle = "ESC", vkCode = VK_ESCAPE),
        MobileKeyDescriptor(id = "key_tab", label = "Tab", keycapSubtitle = "TAB", vkCode = VK_TAB),
        MobileKeyDescriptor(id = "key_caps", label = "Caps", keycapSubtitle = "CAPS", vkCode = VK_CAPITAL),
        MobileKeyDescriptor(id = "key_ins", label = "Ins", keycapSubtitle = "INS", vkCode = VK_INSERT, isExtended = true),
        MobileKeyDescriptor(id = "key_del", label = "Del", keycapSubtitle = "DEL", vkCode = VK_DELETE, isExtended = true),
        MobileKeyDescriptor(id = "key_prtsc", label = "PrtSc", keycapSubtitle = "PRTSC", vkCode = VK_SNAPSHOT, isExtended = true),
    )

    val navigationKeys: List<MobileKeyDescriptor> = listOf(
        MobileKeyDescriptor(id = "key_home", label = "Home", keycapSubtitle = "HOME", vkCode = VK_HOME, isExtended = true),
        MobileKeyDescriptor(id = "key_end", label = "End", keycapSubtitle = "END", vkCode = VK_END, isExtended = true),
        MobileKeyDescriptor(id = "key_pgup", label = "PgUp", keycapSubtitle = "PGUP", vkCode = VK_PRIOR, isExtended = true),
        MobileKeyDescriptor(id = "key_pgdn", label = "PgDn", keycapSubtitle = "PGDN", vkCode = VK_NEXT, isExtended = true),
        MobileKeyDescriptor(id = "key_menu", label = "Menu", keycapSubtitle = "MENU", vkCode = VK_APPS, isExtended = true),
    )

    val spaceKey: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_space",
        label = "空格",
        keycapSubtitle = "Space",
        vkCode = VK_SPACE,
    )

    val backspaceKey: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_backspace",
        label = "退格",
        keycapSubtitle = "Backspace",
        vkCode = VK_BACK,
    )

    val enterKey: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_enter",
        label = "回车",
        keycapSubtitle = "Enter",
        vkCode = VK_RETURN,
    )

    val editingActionKeys: List<MobileKeyDescriptor> = listOf(
        spaceKey,
        backspaceKey,
        enterKey,
    )

    val systemAndNavigationKeys: List<MobileKeyDescriptor> =
        primarySystemKeys + navigationKeys + editingActionKeys

    val arrowUp: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_arrow_up",
        label = "↑",
        keycapSubtitle = "Up",
        vkCode = VK_UP,
        isExtended = true,
    )

    val arrowDown: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_arrow_down",
        label = "↓",
        keycapSubtitle = "Down",
        vkCode = VK_DOWN,
        isExtended = true,
    )

    val arrowLeft: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_arrow_left",
        label = "←",
        keycapSubtitle = "Left",
        vkCode = VK_LEFT,
        isExtended = true,
    )

    val arrowRight: MobileKeyDescriptor = MobileKeyDescriptor(
        id = "key_arrow_right",
        label = "→",
        keycapSubtitle = "Right",
        vkCode = VK_RIGHT,
        isExtended = true,
    )

    val arrowKeys: List<MobileKeyDescriptor> = listOf(
        arrowUp,
        arrowDown,
        arrowLeft,
        arrowRight,
    )

    val functionKeysF1ToF12: List<MobileKeyDescriptor> = (1..12).map { index ->
        MobileKeyDescriptor(
            id = "key_f$index",
            label = "F$index",
            keycapSubtitle = "F$index",
            vkCode = VK_F1 + index - 1,
            isExtended = false,
        )
    }

    val allFunctionPadKeys: List<MobileKeyDescriptor> =
        systemAndNavigationKeys + arrowKeys + functionKeysF1ToF12

    fun comboColumns(isLandscape: Boolean): Int = if (isLandscape) 4 else 3

    fun functionKeyColumns(isLandscape: Boolean): Int = if (isLandscape) 6 else 4

    private data class ModifierSpec(
        val vkCode: Int,
        val maskBit: Int,
        val isExtended: Boolean,
    )

    fun buildKeyComboSteps(
        vkCode: Int,
        isExtended: Boolean = false,
        modifiers: KeyComboModifiers = KeyComboModifiers.None,
    ): List<KeyEventStep> {
        val targetVk = vkCode and 0xFF
        val activeModifiers = buildList {
            if (modifiers.ctrl && targetVk != SessionInputPolicy.VK_LCONTROL) {
                add(ModifierSpec(SessionInputPolicy.VK_LCONTROL, SessionInputPolicy.MOD_MASK_CTRL, false))
            }
            if (modifiers.alt && targetVk != SessionInputPolicy.VK_LMENU) {
                add(ModifierSpec(SessionInputPolicy.VK_LMENU, SessionInputPolicy.MOD_MASK_ALT, false))
            }
            if (modifiers.shift && targetVk != SessionInputPolicy.VK_LSHIFT) {
                add(ModifierSpec(SessionInputPolicy.VK_LSHIFT, SessionInputPolicy.MOD_MASK_SHIFT, false))
            }
            if (modifiers.win && targetVk != SessionInputPolicy.VK_LWIN) {
                add(ModifierSpec(SessionInputPolicy.VK_LWIN, SessionInputPolicy.MOD_MASK_META, true))
            }
        }

        val steps = ArrayList<KeyEventStep>(activeModifiers.size * 2 + 2)
        var runningMask = 0

        // 1. Press modifiers in order, accumulating active MOD_MASK_* bits.
        for (mod in activeModifiers) {
            runningMask = runningMask or mod.maskBit
            val stepMods = if (mod.isExtended) {
                runningMask or SessionInputPolicy.MOD_MASK_EXTENDED
            } else {
                runningMask
            }
            steps.add(
                KeyEventStep(
                    vkCode = mod.vkCode,
                    moonlightKeyCode = SessionInputPolicy.toMoonlightKeyCode(mod.vkCode),
                    keyAction = KEY_ACTION_DOWN,
                    modifiers = stepMods.toByte(),
                    isExtended = mod.isExtended,
                ),
            )
        }

        // 2. Press & release the target key with full modifier mask (+ extended flag if applicable).
        val targetMods = if (isExtended) {
            runningMask or SessionInputPolicy.MOD_MASK_EXTENDED
        } else {
            runningMask
        }
        val targetWireCode = SessionInputPolicy.toMoonlightKeyCode(targetVk)
        steps.add(
            KeyEventStep(
                vkCode = targetVk,
                moonlightKeyCode = targetWireCode,
                keyAction = KEY_ACTION_DOWN,
                modifiers = targetMods.toByte(),
                isExtended = isExtended,
            ),
        )
        steps.add(
            KeyEventStep(
                vkCode = targetVk,
                moonlightKeyCode = targetWireCode,
                keyAction = KEY_ACTION_UP,
                modifiers = targetMods.toByte(),
                isExtended = isExtended,
            ),
        )

        // 3. Release modifiers in exact reverse order so no modifier ever sticks.
        for (mod in activeModifiers.asReversed()) {
            runningMask = runningMask and mod.maskBit.inv()
            steps.add(
                KeyEventStep(
                    vkCode = mod.vkCode,
                    moonlightKeyCode = SessionInputPolicy.toMoonlightKeyCode(mod.vkCode),
                    keyAction = KEY_ACTION_UP,
                    modifiers = runningMask.toByte(),
                    isExtended = mod.isExtended,
                ),
            )
        }

        return steps
    }

    fun buildKeyComboSteps(
        descriptor: MobileKeyDescriptor,
        extraModifiers: KeyComboModifiers = KeyComboModifiers.None,
    ): List<KeyEventStep> = buildKeyComboSteps(
        vkCode = descriptor.vkCode,
        isExtended = descriptor.isExtended,
        modifiers = descriptor.modifiers.mergedWith(extraModifiers),
    )
}
