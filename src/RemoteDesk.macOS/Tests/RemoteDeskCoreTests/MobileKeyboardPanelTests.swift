import XCTest
@testable import RemoteDeskCore

final class MobileKeyboardPanelTests: XCTestCase {
    // MARK: - 1. Catalog Completeness & Metadata

    func testPanelTabsAndSectionsCopy() {
        XCTAssertEqual(MobileKeyboardPanelTab.allCases, [.combos, .functionKeys])
        XCTAssertEqual(MobileKeyboardPanelTab.combos.displayName, "常用组合")
        XCTAssertEqual(MobileKeyboardPanelTab.functionKeys.displayName, "功能键")

        XCTAssertEqual(MobileComboSection.allCases, [.editing, .windowAndSystem])
        XCTAssertEqual(MobileComboSection.editing.displayName, "编辑效率")
        XCTAssertEqual(MobileComboSection.windowAndSystem.displayName, "窗口与系统")
    }

    func testEditingCombosCatalogCompletenessAndVks() {
        let combos = MobileKeyboardPanelPolicy.editingCombos
        XCTAssertEqual(combos.count, 12)
        XCTAssertEqual(Set(combos.map(\.id)).count, combos.count, "Editing combo IDs must be unique")

        let expected: [(label: String, subtitle: String, modifiers: MobileKeyModifiers, vk: Int16)] = [
            ("复制", "Ctrl+C", .ctrl, 0x43),
            ("粘贴", "Ctrl+V", .ctrl, 0x56),
            ("剪切", "Ctrl+X", .ctrl, 0x58),
            ("全选", "Ctrl+A", .ctrl, 0x41),
            ("撤销", "Ctrl+Z", .ctrl, 0x5A),
            ("重做", "Ctrl+Y", .ctrl, 0x59),
            ("保存", "Ctrl+S", .ctrl, 0x53),
            ("查找", "Ctrl+F", .ctrl, 0x46),
            ("新建标签", "Ctrl+T", .ctrl, 0x54),
            ("关闭标签", "Ctrl+W", .ctrl, 0x57),
            ("恢复标签", "Ctrl+Shift+T", [.ctrl, .shift], 0x54),
            ("切换输入法", "Win+Space", .win, 0x20),
        ]

        for (combo, exp) in zip(combos, expected) {
            XCTAssertEqual(combo.section, .editing)
            XCTAssertEqual(combo.label, exp.label)
            XCTAssertEqual(combo.keycapSubtitle, exp.subtitle)
            XCTAssertEqual(combo.modifiers, exp.modifiers)
            XCTAssertEqual(combo.vkCode, exp.vk)
            XCTAssertFalse(combo.isExtended)
            XCTAssertNil(combo.nativeHotkeyId)
        }
    }

    func testWindowAndSystemCombosCatalogAndNativeHotkeyIds() {
        let combos = MobileKeyboardPanelPolicy.windowAndSystemCombos
        XCTAssertEqual(combos.count, 10)
        XCTAssertEqual(Set(combos.map(\.id)).count, combos.count, "Window & system combo IDs must be unique")

        let expected: [(label: String, subtitle: String, modifiers: MobileKeyModifiers, vk: Int16, isExtended: Bool, nativeId: Int32?)] = [
            ("切换窗口", "Alt+Tab", .alt, 0x09, false, StreamCoreBridge.hotkeyAltTab),
            ("关闭窗口", "Alt+F4", .alt, 0x73, false, nil),
            ("显示桌面", "Win+D", .win, 0x44, false, StreamCoreBridge.hotkeyWinD),
            ("任务视图", "Win+Tab", .win, 0x09, false, nil),
            ("资源管理器", "Win+E", .win, 0x45, false, nil),
            ("运行", "Win+R", .win, 0x52, false, nil),
            ("区域截屏", "Win+Shift+S", [.win, .shift], 0x53, false, nil),
            ("任务管理器", "Ctrl+Shift+Esc", [.ctrl, .shift], 0x1B, false, StreamCoreBridge.hotkeyCtrlShiftEsc),
            ("锁屏", "Win+L", .win, 0x4C, false, StreamCoreBridge.hotkeyWinL),
            ("安全选项", "Ctrl+Alt+Del", [.ctrl, .alt], 0x2E, true, StreamCoreBridge.hotkeyCtrlAltDel),
        ]

        for (combo, exp) in zip(combos, expected) {
            XCTAssertEqual(combo.section, .windowAndSystem)
            XCTAssertEqual(combo.label, exp.label)
            XCTAssertEqual(combo.keycapSubtitle, exp.subtitle)
            XCTAssertEqual(combo.modifiers, exp.modifiers)
            XCTAssertEqual(combo.vkCode, exp.vk)
            XCTAssertEqual(combo.isExtended, exp.isExtended)
            XCTAssertEqual(combo.nativeHotkeyId, exp.nativeId)
        }

        XCTAssertEqual(
            Set(MobileKeyboardPanelPolicy.allCombos.map(\.id)).count,
            MobileKeyboardPanelPolicy.allCombos.count
        )
    }

    func testFunctionKeysNavigationArrowsAndF1ToF12() {
        let navKeys = MobileKeyboardPanelPolicy.navigationAndSystemKeys
        XCTAssertEqual(navKeys.count, 14)

        let expectedNav: [(label: String, vk: Int16, isExtended: Bool)] = [
            ("Esc", 0x1B, false),
            ("Tab", 0x09, false),
            ("Caps", 0x14, false),
            ("Ins", 0x2D, true),
            ("Del", 0x2E, true),
            ("PrtSc", 0x2C, true),
            ("Home", 0x24, true),
            ("End", 0x23, true),
            ("PgUp", 0x21, true),
            ("PgDn", 0x22, true),
            ("Menu", 0x5D, true),
            ("空格", 0x20, false),
            ("退格", 0x08, false),
            ("回车", 0x0D, false),
        ]

        for (key, exp) in zip(navKeys, expectedNav) {
            XCTAssertEqual(key.category, .navigationAndSystem)
            XCTAssertEqual(key.label, exp.label)
            XCTAssertEqual(key.vkCode, exp.vk)
            XCTAssertEqual(key.isExtended, exp.isExtended, "Extended flag mismatch for \(exp.label)")
        }

        // Dedicated D-pad arrows
        let arrows = MobileKeyboardPanelPolicy.arrowKeys
        XCTAssertEqual(arrows.count, 4)
        XCTAssertEqual(MobileKeyboardPanelPolicy.arrowUpKey.vkCode, 0x26)
        XCTAssertEqual(MobileKeyboardPanelPolicy.arrowDownKey.vkCode, 0x28)
        XCTAssertEqual(MobileKeyboardPanelPolicy.arrowLeftKey.vkCode, 0x25)
        XCTAssertEqual(MobileKeyboardPanelPolicy.arrowRightKey.vkCode, 0x27)
        for arrow in arrows {
            XCTAssertTrue(arrow.isExtended, "Arrow \(arrow.label) must set isExtended = true")
        }

        // Complete F1-F12
        let fKeys = MobileKeyboardPanelPolicy.fKeys
        XCTAssertEqual(fKeys.count, 12)
        for (idx, fKey) in fKeys.enumerated() {
            XCTAssertEqual(fKey.label, "F\(idx + 1)")
            XCTAssertEqual(fKey.vkCode, Int16(0x70 + idx))
            XCTAssertFalse(fKey.isExtended)
        }

        let all = MobileKeyboardPanelPolicy.allFunctionKeys
        XCTAssertEqual(all.count, 14 + 4 + 12)
        XCTAssertEqual(Set(all.map(\.id)).count, all.count, "Function key IDs must be unique")
    }

    // MARK: - 2. Balanced Key-Combo Step Engine

    func testBuildStepsForSingleNonExtendedKey() {
        let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(vkCode: MobileKeyboardPanelPolicy.vkEscape)
        XCTAssertEqual(steps.count, 2)
        XCTAssertEqual(steps[0], KeyEventStep(
            moonlightKeyCode: SessionInputPolicy.toMoonlightKeyCode(0x1B),
            keyAction: StreamCoreBridge.keyDown,
            modifiers: 0
        ))
        XCTAssertEqual(steps[1], KeyEventStep(
            moonlightKeyCode: SessionInputPolicy.toMoonlightKeyCode(0x1B),
            keyAction: StreamCoreBridge.keyUp,
            modifiers: 0
        ))
    }

    func testBuildStepsForSingleExtendedKey() {
        let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(
            for: MobileKeyboardPanelPolicy.arrowUpKey
        )
        XCTAssertEqual(steps.count, 2)
        XCTAssertEqual(steps[0].rawVkCode, 0x26)
        XCTAssertTrue(steps[0].isKeyDown)
        XCTAssertEqual(steps[0].modifierMask, SessionInputPolicy.modMaskExtended)
        XCTAssertEqual(steps[1].rawVkCode, 0x26)
        XCTAssertTrue(steps[1].isKeyUp)
        XCTAssertEqual(steps[1].modifierMask, SessionInputPolicy.modMaskExtended)
    }

    func testBuildStepsForCtrlShiftTMultiModifierCombo() {
        let combo = try! XCTUnwrap(MobileKeyboardPanelPolicy.editingCombos.first { $0.id == "reopen_tab" })
        let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(for: combo)

        // Expected: LCtrl DOWN -> LShift DOWN -> T DOWN -> T UP -> LShift UP -> LCtrl UP
        XCTAssertEqual(steps.count, 6)
        assertStepsBalanced(steps)

        XCTAssertEqual(steps[0].rawVkCode, Int16(SessionInputPolicy.vkLControl))
        XCTAssertTrue(steps[0].isKeyDown)
        XCTAssertEqual(steps[0].modifierMask, SessionInputPolicy.modMaskCtrl)

        XCTAssertEqual(steps[1].rawVkCode, Int16(SessionInputPolicy.vkLShift))
        XCTAssertTrue(steps[1].isKeyDown)
        XCTAssertEqual(steps[1].modifierMask, SessionInputPolicy.modMaskCtrl | SessionInputPolicy.modMaskShift)

        XCTAssertEqual(steps[2].rawVkCode, 0x54)
        XCTAssertTrue(steps[2].isKeyDown)
        XCTAssertEqual(steps[2].modifierMask, SessionInputPolicy.modMaskCtrl | SessionInputPolicy.modMaskShift)

        XCTAssertEqual(steps[3].rawVkCode, 0x54)
        XCTAssertTrue(steps[3].isKeyUp)
        XCTAssertEqual(steps[3].modifierMask, SessionInputPolicy.modMaskCtrl | SessionInputPolicy.modMaskShift)

        XCTAssertEqual(steps[4].rawVkCode, Int16(SessionInputPolicy.vkLShift))
        XCTAssertTrue(steps[4].isKeyUp)
        XCTAssertEqual(steps[4].modifierMask, SessionInputPolicy.modMaskCtrl)

        XCTAssertEqual(steps[5].rawVkCode, Int16(SessionInputPolicy.vkLControl))
        XCTAssertTrue(steps[5].isKeyUp)
        XCTAssertEqual(steps[5].modifierMask, 0)
    }

    func testBuildStepsForWinShiftSScreenshotCombo() {
        let combo = try! XCTUnwrap(MobileKeyboardPanelPolicy.windowAndSystemCombos.first { $0.id == "win_shift_s" })
        let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(for: combo)

        // Canonical order: LShift DOWN -> LWin DOWN (with Extended) -> S DOWN -> S UP -> LWin UP -> LShift UP
        XCTAssertEqual(steps.count, 6)
        assertStepsBalanced(steps)

        XCTAssertEqual(steps[0].rawVkCode, Int16(SessionInputPolicy.vkLShift))
        XCTAssertTrue(steps[0].isKeyDown)
        XCTAssertEqual(steps[0].modifierMask, SessionInputPolicy.modMaskShift)

        XCTAssertEqual(steps[1].rawVkCode, Int16(SessionInputPolicy.vkLWin))
        XCTAssertTrue(steps[1].isKeyDown)
        XCTAssertEqual(
            steps[1].modifierMask,
            SessionInputPolicy.modMaskShift | SessionInputPolicy.modMaskMeta | SessionInputPolicy.modMaskExtended
        )

        XCTAssertEqual(steps[2].rawVkCode, 0x53)
        XCTAssertTrue(steps[2].isKeyDown)
        XCTAssertEqual(steps[2].modifierMask, SessionInputPolicy.modMaskShift | SessionInputPolicy.modMaskMeta)

        XCTAssertEqual(steps[3].rawVkCode, 0x53)
        XCTAssertTrue(steps[3].isKeyUp)
        XCTAssertEqual(steps[3].modifierMask, SessionInputPolicy.modMaskShift | SessionInputPolicy.modMaskMeta)

        XCTAssertEqual(steps[4].rawVkCode, Int16(SessionInputPolicy.vkLWin))
        XCTAssertTrue(steps[4].isKeyUp)
        XCTAssertEqual(steps[4].modifierMask, SessionInputPolicy.modMaskShift)

        XCTAssertEqual(steps[5].rawVkCode, Int16(SessionInputPolicy.vkLShift))
        XCTAssertTrue(steps[5].isKeyUp)
        XCTAssertEqual(steps[5].modifierMask, 0)
    }

    func testBuildStepsForStickyModifiersCombinedWithExtendedNavigationKey() {
        let sticky: MobileKeyModifiers = [.ctrl, .alt, .shift, .win]
        let delKey = try! XCTUnwrap(MobileKeyboardPanelPolicy.navigationAndSystemKeys.first { $0.id == "del" })
        let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(for: delKey, modifiers: sticky)

        // 4 modifiers down + Del down + Del up + 4 modifiers up = 10 steps
        XCTAssertEqual(steps.count, 10)
        assertStepsBalanced(steps)

        // Verify target key steps carry all 4 modifiers + extended flag
        let expectedTargetMask: UInt8 =
            SessionInputPolicy.modMaskCtrl
            | SessionInputPolicy.modMaskAlt
            | SessionInputPolicy.modMaskShift
            | SessionInputPolicy.modMaskMeta
            | SessionInputPolicy.modMaskExtended
        XCTAssertEqual(steps[4].rawVkCode, 0x2E)
        XCTAssertTrue(steps[4].isKeyDown)
        XCTAssertEqual(steps[4].modifierMask, expectedTargetMask)
        XCTAssertEqual(steps[5].rawVkCode, 0x2E)
        XCTAssertTrue(steps[5].isKeyUp)
        XCTAssertEqual(steps[5].modifierMask, expectedTargetMask)

        // Verify exact reverse release order: Win -> Shift -> Alt -> Ctrl
        XCTAssertEqual(steps[6].rawVkCode, Int16(SessionInputPolicy.vkLWin))
        XCTAssertEqual(steps[7].rawVkCode, Int16(SessionInputPolicy.vkLShift))
        XCTAssertEqual(steps[8].rawVkCode, Int16(SessionInputPolicy.vkLMenu))
        XCTAssertEqual(steps[9].rawVkCode, Int16(SessionInputPolicy.vkLControl))
        XCTAssertEqual(steps[9].modifierMask, 0)
    }

    func testResolveDispatchPlanPreservesNativeHotkeysAndSupportsStickyExtension() {
        let altTab = try! XCTUnwrap(MobileKeyboardPanelPolicy.windowAndSystemCombos.first { $0.id == "alt_tab" })
        let ctrlAltDel = try! XCTUnwrap(MobileKeyboardPanelPolicy.windowAndSystemCombos.first { $0.id == "ctrl_alt_del" })
        let copy = try! XCTUnwrap(MobileKeyboardPanelPolicy.editingCombos.first { $0.id == "copy" })

        // Native hotkey preserved when no extra sticky modifiers are set
        XCTAssertEqual(
            MobileKeyboardPanelPolicy.resolveDispatchPlan(for: altTab),
            .nativeHotkey(StreamCoreBridge.hotkeyAltTab)
        )
        XCTAssertEqual(
            MobileKeyboardPanelPolicy.resolveDispatchPlan(for: ctrlAltDel),
            .nativeHotkey(StreamCoreBridge.hotkeyCtrlAltDel)
        )
        // Redundant sticky modifier already part of combo still uses native hotkey
        XCTAssertEqual(
            MobileKeyboardPanelPolicy.resolveDispatchPlan(for: altTab, extraModifiers: .alt),
            .nativeHotkey(StreamCoreBridge.hotkeyAltTab)
        )

        // Extending Alt+Tab with sticky Shift synthesizes Alt+Shift+Tab key steps
        let extendedPlan = MobileKeyboardPanelPolicy.resolveDispatchPlan(for: altTab, extraModifiers: .shift)
        if case .keySteps(let steps) = extendedPlan {
            XCTAssertEqual(steps.count, 6)
            assertStepsBalanced(steps)
            XCTAssertEqual(steps[0].rawVkCode, Int16(SessionInputPolicy.vkLMenu))
            XCTAssertEqual(steps[1].rawVkCode, Int16(SessionInputPolicy.vkLShift))
            XCTAssertEqual(steps[2].rawVkCode, 0x09)
            XCTAssertEqual(steps[5].modifierMask, 0)
        } else {
            XCTFail("Expected synthesized keySteps when sticky Shift extends Alt+Tab")
        }

        // Standard non-native combo synthesizes balanced steps
        if case .keySteps(let copySteps) = MobileKeyboardPanelPolicy.resolveDispatchPlan(for: copy) {
            XCTAssertEqual(copySteps.count, 4)
            assertStepsBalanced(copySteps)
            XCTAssertEqual(copySteps[0].rawVkCode, Int16(SessionInputPolicy.vkLControl))
            XCTAssertEqual(copySteps[1].rawVkCode, 0x43)
            XCTAssertEqual(copySteps[2].rawVkCode, 0x43)
            XCTAssertEqual(copySteps[3].rawVkCode, Int16(SessionInputPolicy.vkLControl))
            XCTAssertEqual(copySteps[3].modifierMask, 0)
        } else {
            XCTFail("Expected keySteps for Ctrl+C")
        }
    }

    func testDeduplicatesTargetIfTargetMatchesModifier() {
        let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(
            vkCode: Int16(SessionInputPolicy.vkLWin),
            isExtended: true,
            modifiers: [.win]
        )
        XCTAssertEqual(steps.count, 2)
        assertStepsBalanced(steps)
    }

    func testAllCatalogCombosProduceBalancedSteps() {
        for combo in MobileKeyboardPanelPolicy.allCombos {
            let steps = MobileKeyboardPanelPolicy.buildKeyComboSteps(for: combo)
            XCTAssertGreaterThanOrEqual(steps.count, 4, "Combo \(combo.id) must press at least one modifier + target")
            assertStepsBalanced(steps, context: combo.id)
            XCTAssertEqual(steps.last?.modifierMask, 0, "Combo \(combo.id) must release with zero modifier mask")
        }
    }

    // MARK: - Helpers

    /// Verifies exact LIFO balance: every KEY_DOWN is paired with a KEY_UP in reverse order,
    /// leaving zero keys held down.
    private func assertStepsBalanced(_ steps: [KeyEventStep], context: String = "") {
        XCTAssertEqual(steps.count % 2, 0, "Steps must be even count (\(context))")
        var stack: [Int16] = []
        for step in steps {
            if step.isKeyDown {
                stack.append(step.moonlightKeyCode)
            } else if step.isKeyUp {
                XCTAssertEqual(stack.popLast(), step.moonlightKeyCode, "Unbalanced KEY_UP order (\(context))")
            } else {
                XCTFail("Unexpected keyAction \(step.keyAction) (\(context))")
            }
        }
        XCTAssertTrue(stack.isEmpty, "Keys left pressed down: \(stack) (\(context))")
    }
}
